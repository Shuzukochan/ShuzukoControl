"""
Shuzuko Control — Real-Time RVC v2 Voice Changer Engine (CUDA 12.8 / RTX 50-Series Optimized).
Fast 0.2s startup: imports only sounddevice + numpy immediately so audio devices populate instantly,
and lazily loads PyTorch CUDA 12.8 + ContentVec768 + FCPE when loading a voice model.
"""
import collections
import ctypes
import json
import math
import os
import queue
import sys
import time
import threading
import traceback

# Clear any inherited SetDllDirectory (e.g. from vendor RGB DLL loaders) so PyTorch c10.dll
# always loads the modern System32 msvcp140.dll instead of an older vendor runtime (fixes WinError 1114).
try:
    ctypes.windll.kernel32.SetDllDirectoryW(None)
except Exception:
    pass

# PyTorch 2.6+ defaults torch.load(weights_only=True), which breaks bundled torchfcpe/RVC checkpoints
os.environ.setdefault("TORCH_FORCE_NO_WEIGHTS_ONLY_LOAD", "1")
os.environ.setdefault("HF_HUB_OFFLINE", "1")
os.environ.setdefault("TRANSFORMERS_OFFLINE", "1")

import numpy as np
import sounddevice as sd

# Lazily loaded ML modules (keeps startup & device discovery under 0.3 seconds!)
torch = None
F = None
tat = None
HubertModelWithFinalProj = None
RvcSynthesizer = None
torchfcpe = None
faiss = None


def emit(obj: dict):
    sys.stdout.write(json.dumps(obj, ensure_ascii=False) + "\n")
    sys.stdout.flush()


class RealtimeVoiceEngine:
    def __init__(self, tools_dir: str):
        self.tools_dir = tools_dir
        self.ml_loaded = False
        self.device = None
        self.is_half = False
        self.dtype = None

        self.hubert = None
        self.fcpe_model = None
        self.net_g = None
        self.model_sr = 40000
        self.model_version = "v2"
        self.model_f0 = True
        self.faiss_index = None
        self.big_npy = None

        # Live runtime parameters (thread-safe updates without restarting audio)
        self.pitch = 9.0            # +9..+10 semitones sounds far more natural in Vietnamese than +12
        self.index_rate = 0.50
        self.noise_gate_db = -45.0
        self.output_gain = 1.0
        self.bypass = False
        self.chunk_ms = 160
        self.extra_ms = 1100
        self.sola_ms = 40
        self.protect = 0.33
        self.rms_mix_rate = 0.25
        self.speaker_id = 0

        self.running = False
        self.in_stream = None
        self.out_stream = None
        self.mon_stream = None
        self.lock = threading.Lock()
        self.in_queue = queue.Queue()
        self.in_accum = np.zeros(0, dtype=np.float32)
        self.out_lock = threading.Lock()
        self.out_fifo = np.zeros(0, dtype=np.float32)
        self.out_primed = False
        self.mon_lock = threading.Lock()
        self.mon_fifo = np.zeros(0, dtype=np.float32)
        self.mon_primed = False
        self.gate_hold_ms = 0.0
        self.was_gate_open = False

        # Audio buffers
        self.work_sr = 40000
        self.block_frame = 6400
        self.input_wav = np.zeros(16000, dtype=np.float32)
        self.sola_buffer = np.zeros(1280, dtype=np.float32)
        self.resampler_in_to_16k = None
        self.resampler_model_to_out = None
        self.resampler_in_to_out = None
        self.resampler_out_to_mon = None
        self.last_status_ts = 0.0
        self.last_infer_ms = 0.0

    def ensure_ml_imports(self):
        global torch, F, tat, HubertModelWithFinalProj, RvcSynthesizer, torchfcpe, faiss
        if self.ml_loaded:
            return

        emit({"event": "log", "msg": "Loading PyTorch CUDA 12.8 & Transformers onto GPU..."})
        import torch as _torch
        import torch.nn.functional as _F
        import torchaudio.transforms as _tat
        from rvc_models import HubertModelWithFinalProj as _Hubert, RvcSynthesizer as _Synth

        torch = _torch
        F = _F
        tat = _tat
        HubertModelWithFinalProj = _Hubert
        RvcSynthesizer = _Synth

        try:
            import torchfcpe as _fcpe
            torchfcpe = _fcpe
        except Exception:
            torchfcpe = None

        try:
            import faiss as _faiss
            faiss = _faiss
        except Exception:
            faiss = None

        self.device = torch.device("cuda:0" if torch.cuda.is_available() else "cpu")
        self.is_half = self.device.type == "cuda"
        self.dtype = torch.float16 if self.is_half else torch.float32
        self.ml_loaded = True

        gpu_name = torch.cuda.get_device_name(0) if torch.cuda.is_available() else "CPU"
        emit({"event": "gpu_ready", "device": str(self.device), "gpu": gpu_name, "torch": torch.__version__})

    def ensure_base_models(self):
        self.ensure_ml_imports()

        if self.hubert is None:
            cv_dir = os.path.join(self.tools_dir, "contentvec")
            if not os.path.exists(os.path.join(cv_dir, "pytorch_model.bin")):
                raise FileNotFoundError(f"ContentVec model not found in {cv_dir}")
            emit({"event": "log", "msg": "Loading ContentVec768 onto GPU..."})
            self.hubert = HubertModelWithFinalProj.from_pretrained(cv_dir, local_files_only=True)
            self.hubert = self.hubert.to(self.device)
            if self.is_half:
                self.hubert = self.hubert.half()
            self.hubert.eval()

        if self.fcpe_model is None and torchfcpe is not None:
            emit({"event": "log", "msg": "Loading FCPE pitch extractor onto GPU..."})
            self.fcpe_model = torchfcpe.spawn_bundled_infer_model(device=str(self.device))

    def load_voice_model(self, pth_path: str, index_path: str = ""):
        t0 = time.perf_counter()
        self.ensure_base_models()

        if not os.path.exists(pth_path):
            raise FileNotFoundError(f"Model file not found: {pth_path}")

        emit({"event": "log", "msg": f"Loading voice weights: {os.path.basename(pth_path)}..."})
        cpt = torch.load(pth_path, map_location="cpu", weights_only=False)
        cfg = list(cpt["config"])
        sr = int(cfg[-1])
        version = str(cpt.get("version", "v1"))
        use_f0 = int(cpt.get("f0", 1)) == 1
        if "emb_g.weight" in cpt["weight"]:
            cfg[-3] = cpt["weight"]["emb_g.weight"].shape[0]

        net = RvcSynthesizer(*cfg, version=version, use_f0=use_f0, is_half=self.is_half)
        if hasattr(net, "enc_q"):
            del net.enc_q
        net.load_state_dict(cpt["weight"], strict=False)
        net.eval()
        try:
            net.remove_weight_norm()
        except Exception:
            pass
        net = net.to(self.device)
        if self.is_half:
            net = net.half()

        # Optional FAISS .index retrieval
        f_idx = None
        b_npy = None
        if index_path and os.path.exists(index_path) and faiss is not None:
            try:
                f_idx = faiss.read_index(index_path)
                b_npy = f_idx.reconstruct_n(0, f_idx.ntotal)
            except Exception as ex:
                emit({"event": "log", "msg": f"Index skipped: {ex}"})

        with self.lock:
            self.net_g = net
            self.model_sr = sr
            self.model_version = version
            self.model_f0 = use_f0
            self.faiss_index = f_idx
            self.big_npy = b_npy
            self.resampler_model_to_out = None

        self._warmup()

        dt = (time.perf_counter() - t0) * 1000.0
        emit({
            "event": "model_loaded",
            "pth": pth_path,
            "sr": sr,
            "version": version,
            "f0": use_f0,
            "has_index": f_idx is not None,
            "load_ms": round(dt, 1),
        })

    def _warmup(self):
        if self.net_g is None or self.hubert is None:
            return
        with torch.no_grad():
            dummy = torch.zeros(16000, device=self.device, dtype=torch.float32)
            try:
                self._infer_16k(dummy, skip_head=20, return_length=20)
            except Exception:
                pass

    def _extract_f0(self, wav_16k, target_len: int) -> tuple:
        with torch.no_grad():
            if self.fcpe_model is not None:
                f0 = self.fcpe_model.infer(
                    wav_16k.unsqueeze(0).unsqueeze(-1).float(),
                    sr=16000,
                    decoder_mode="local_argmax",
                    threshold=0.006,
                    f0_min=50,
                    f0_max=1100,
                    interp_uv=False,
                    output_interp_target_length=target_len,
                )
                f0 = f0.squeeze(0).squeeze(-1)
                # 3-frame median smoothing on voiced frames to eliminate robotic pitch chirps on Vietnamese tones
                if f0.numel() >= 3:
                    f0_pad = F.pad(f0.unsqueeze(0).unsqueeze(0), (1, 1), mode="replicate").squeeze(0).squeeze(0)
                    stacked = torch.stack([f0_pad[:-2], f0_pad[1:-1], f0_pad[2:]], dim=0)
                    med = stacked.median(dim=0).values
                    voiced = f0 > 1.0
                    f0 = torch.where(voiced & (med > 1.0), med, f0)
            else:
                f0 = torch.full((target_len,), 180.0, device=self.device, dtype=torch.float32)

            f0 = f0 * (2.0 ** (float(self.pitch) / 12.0))

            f0_mel_min = 1127.0 * math.log(1.0 + 50.0 / 700.0)
            f0_mel_max = 1127.0 * math.log(1.0 + 1100.0 / 700.0)
            f0_mel = 1127.0 * torch.log(1.0 + f0 / 700.0)
            mask = f0_mel > 0
            f0_mel[mask] = (f0_mel[mask] - f0_mel_min) * 254.0 / (f0_mel_max - f0_mel_min) + 1.0
            f0_mel = torch.clamp(f0_mel, 1.0, 255.0)
            f0_coarse = torch.round(f0_mel).long()
            f0_coarse[~mask] = 1
            return f0_coarse.unsqueeze(0), f0.unsqueeze(0)

    def _infer_16k(self, wav_16k, skip_head: int, return_length: int):
        with torch.no_grad():
            feats = wav_16k.unsqueeze(0).to(self.dtype)
            out = self.hubert(feats, output_hidden_states=(self.model_version == "v1"))
            if self.model_version == "v2":
                phone = out.last_hidden_state
            else:
                phone = self.hubert.final_proj(out.hidden_states[9])

            phone_orig = phone
            if self.faiss_index is not None and self.big_npy is not None and self.index_rate > 0.01:
                try:
                    npy = phone[0].float().cpu().numpy()
                    score, ix = self.faiss_index.search(npy, k=8)
                    weight = np.square(1.0 / np.maximum(score, 1e-6))
                    weight /= weight.sum(axis=1, keepdims=True)
                    reconstructed = np.sum(self.big_npy[ix] * np.expand_dims(weight, axis=2), axis=1)
                    reconstructed_t = torch.from_numpy(reconstructed).to(device=self.device, dtype=phone.dtype).unsqueeze(0)
                    phone = reconstructed_t * self.index_rate + phone * (1.0 - self.index_rate)
                except Exception:
                    pass

            phone = F.interpolate(phone.permute(0, 2, 1), scale_factor=2.0, mode="nearest").permute(0, 2, 1)
            phone_orig_up = F.interpolate(phone_orig.permute(0, 2, 1), scale_factor=2.0, mode="nearest").permute(0, 2, 1)
            p_len = phone.shape[1]

            if self.model_f0:
                pitch_coarse, nsff0 = self._extract_f0(wav_16k, p_len)
                # Voiceless consonant protection (preserves crisp s/x/t/ch/kh in Vietnamese)
                if self.protect < 0.5 and phone_orig_up.shape == phone.shape:
                    uv_mask = (nsff0 < 1.0).unsqueeze(-1).to(phone.dtype)
                    phone = phone * (1.0 - uv_mask * (1.0 - self.protect)) + phone_orig_up * (uv_mask * (1.0 - self.protect))
            else:
                pitch_coarse, nsff0 = None, None

            lengths = torch.tensor([p_len], device=self.device, dtype=torch.long)
            sid = torch.tensor([self.speaker_id], device=self.device, dtype=torch.long)

            actual_skip = max(0, min(skip_head, max(0, p_len - return_length)))
            actual_ret = min(return_length, p_len - actual_skip)

            audio = self.net_g.infer(
                phone.to(self.dtype),
                lengths,
                pitch_coarse,
                nsff0.float() if nsff0 is not None else None,
                sid,
                skip_head=actual_skip,
                return_length=actual_ret,
            )
            return audio[0, 0].float()

    def list_devices(self):
        # Refresh PortAudio device list so newly-installed VB-Cable or hot-plugged headsets appear immediately
        try:
            sd._terminate()
            sd._initialize()
        except Exception:
            pass

        devices = sd.query_devices()
        hostapis = sd.query_hostapis()
        inputs = []
        outputs = []
        wasapi_idx = None
        for idx, api in enumerate(hostapis):
            if "WASAPI" in api["name"].upper():
                wasapi_idx = idx
                break

        for i, d in enumerate(devices):
            if wasapi_idx is not None and d["hostapi"] != wasapi_idx:
                continue
            item = {
                "index": i,
                "name": d["name"],
                "sr": int(d["default_samplerate"]),
                "in_ch": int(d["max_input_channels"]),
                "out_ch": int(d["max_output_channels"]),
            }
            if d["max_input_channels"] > 0:
                inputs.append(item)
            if d["max_output_channels"] > 0:
                outputs.append(item)

        if not inputs and not outputs:
            for i, d in enumerate(devices):
                item = {
                    "index": i,
                    "name": d["name"],
                    "sr": int(d["default_samplerate"]),
                    "in_ch": int(d["max_input_channels"]),
                    "out_ch": int(d["max_output_channels"]),
                }
                if d["max_input_channels"] > 0:
                    inputs.append(item)
                if d["max_output_channels"] > 0:
                    outputs.append(item)

        emit({"event": "devices", "inputs": inputs, "outputs": outputs})

    def _smart_mono(self, indata: np.ndarray) -> np.ndarray:
        if indata.ndim == 1 or indata.shape[1] == 1:
            return indata[:, 0].astype(np.float32, copy=True) if indata.ndim > 1 else indata.astype(np.float32, copy=True)
        left = indata[:, 0].astype(np.float32, copy=False)
        right = indata[:, 1].astype(np.float32, copy=False)
        e_l = float(np.dot(left, left))
        e_r = float(np.dot(right, right))
        # If one channel is silent/weak (mono mic plugged into stereo USB interface like XOX K10), use dominant channel
        if e_l > 4.0 * e_r + 1e-9:
            return left.copy()
        if e_r > 4.0 * e_l + 1e-9:
            return right.copy()
        # If L and R are phase-inverted (balanced/karaoke interface), summing cancels voice -> pick Left
        denom = math.sqrt(e_l * e_r) + 1e-9
        if float(np.dot(left, right)) / denom < -0.25:
            return left.copy()
        return (0.5 * (left + right)).astype(np.float32)

    def _in_callback(self, indata, frames, time_info, status):
        if not self.running:
            return
        mono = self._smart_mono(indata)
        if len(self.in_accum) == 0:
            self.in_accum = mono
        else:
            self.in_accum = np.concatenate((self.in_accum, mono))

        while len(self.in_accum) >= self.in_block:
            block = self.in_accum[:self.in_block].copy()
            self.in_accum = self.in_accum[self.in_block:]
            # Keep queue bounded (max 3 blocks) so latency never drifts
            while self.in_queue.qsize() >= 3:
                try:
                    self.in_queue.get_nowait()
                except queue.Empty:
                    break
            self.in_queue.put_nowait(block)

    def _out_callback(self, outdata, frames, time_info, status):
        with self.out_lock:
            if not self.out_primed:
                if len(self.out_fifo) >= self.out_block:
                    self.out_primed = True
                else:
                    outdata.fill(0.0)
                    return
            if len(self.out_fifo) >= frames:
                chunk = self.out_fifo[:frames]
                self.out_fifo = self.out_fifo[frames:]
                outdata[:] = chunk[:, None]
            elif len(self.out_fifo) > 0:
                n = len(self.out_fifo)
                outdata[:n] = self.out_fifo[:, None]
                outdata[n:] = 0.0
                self.out_fifo = np.zeros(0, dtype=np.float32)
            else:
                outdata.fill(0.0)

    def _mon_callback(self, outdata, frames, time_info, status):
        with self.mon_lock:
            if not self.mon_primed:
                if len(self.mon_fifo) >= self.mon_block:
                    self.mon_primed = True
                else:
                    outdata.fill(0.0)
                    return
            if len(self.mon_fifo) >= frames:
                chunk = self.mon_fifo[:frames]
                self.mon_fifo = self.mon_fifo[frames:]
                outdata[:] = chunk[:, None]
            elif len(self.mon_fifo) > 0:
                n = len(self.mon_fifo)
                outdata[:n] = self.mon_fifo[:, None]
                outdata[n:] = 0.0
                self.mon_fifo = np.zeros(0, dtype=np.float32)
            else:
                outdata.fill(0.0)

    def start(self, cfg: dict):
        self.stop()
        self.ensure_ml_imports()
        with self.lock:
            self.pitch = float(cfg.get("pitch", self.pitch))
            self.index_rate = float(cfg.get("index_rate", self.index_rate))
            self.noise_gate_db = float(cfg.get("noise_gate_db", self.noise_gate_db))
            self.output_gain = float(cfg.get("output_gain", self.output_gain))
            self.bypass = bool(cfg.get("bypass", self.bypass))
            self.chunk_ms = max(120, min(500, int(cfg.get("chunk_ms", 160))))
            self.extra_ms = max(1000, min(1500, int(cfg.get("extra_ms", 1100))))

        in_idx = cfg.get("input_dev")
        out_idx = cfg.get("output_dev")
        mon_idx = cfg.get("monitor_dev")

        in_info = sd.query_devices(in_idx, "input")
        out_info = sd.query_devices(out_idx, "output")
        self.in_sr = int(in_info["default_samplerate"])
        self.out_sr = int(out_info["default_samplerate"])

        chunk_10ms = max(12, int(round(self.chunk_ms / 10.0)))
        sola_10ms = max(3, int(round(self.sola_ms / 10.0)))
        extra_10ms = max(100, int(round(self.extra_ms / 10.0)))

        self.chunk_frames_100hz = chunk_10ms
        self.sola_frames_100hz = sola_10ms
        self.extra_frames_100hz = extra_10ms
        self.tail_frames_100hz = 4
        self.total_frames_100hz = extra_10ms + chunk_10ms + sola_10ms + self.tail_frames_100hz + 4

        self.in_block = int(round(self.in_sr * chunk_10ms / 100.0))
        self.out_block = int(round(self.out_sr * chunk_10ms / 100.0))
        self.mon_block = self.out_block
        self.sola_samples = int(round(self.out_sr * sola_10ms / 100.0))
        self.sola_search = int(round(self.out_sr * 0.015))
        self.tail_samples_out = int(round(self.out_sr * self.tail_frames_100hz / 100.0))

        # Keep rolling ring buffer in native input sample rate -> ZERO chunk-boundary resampling clicks!
        self.ring_in_len = int(round(self.in_sr * self.total_frames_100hz / 100.0))
        self.ring_in = np.zeros(self.ring_in_len, dtype=np.float32)
        self.sola_buf = np.zeros(self.sola_samples, dtype=np.float32)

        self.fade_in = np.sin(0.5 * np.pi * np.linspace(0.0, 1.0, self.sola_samples, dtype=np.float32)) ** 2
        self.fade_out = 1.0 - self.fade_in

        self.resampler_in_to_16k = tat.Resample(self.in_sr, 16000).to(self.device) if self.in_sr != 16000 else None
        self.resampler_model_to_out = None
        self.resampler_in_to_out = tat.Resample(self.in_sr, self.out_sr).to(self.device) if self.in_sr != self.out_sr else None

        # Reset non-blocking callback FIFOs
        while not self.in_queue.empty():
            try:
                self.in_queue.get_nowait()
            except queue.Empty:
                break
        self.in_accum = np.zeros(0, dtype=np.float32)
        with self.out_lock:
            self.out_fifo = np.zeros(0, dtype=np.float32)
            self.out_primed = False
        with self.mon_lock:
            self.mon_fifo = np.zeros(0, dtype=np.float32)
            self.mon_primed = False
        self.gate_hold_ms = 0.0
        self.was_gate_open = False
        self.running = True

        # Open stereo natively if device has 2ch (prevents Windows mono downmix cancellation on XOX K10!)
        in_ch = min(2, max(1, int(in_info["max_input_channels"])))
        try:
            self.in_stream = sd.InputStream(
                device=in_idx,
                samplerate=self.in_sr,
                channels=in_ch,
                dtype="float32",
                latency="low",
                callback=self._in_callback,
            )
        except Exception:
            self.in_stream = sd.InputStream(
                device=in_idx,
                samplerate=self.in_sr,
                channels=1,
                dtype="float32",
                latency="low",
                callback=self._in_callback,
            )

        self.out_stream = sd.OutputStream(
            device=out_idx,
            samplerate=self.out_sr,
            channels=min(2, int(out_info["max_output_channels"])),
            dtype="float32",
            latency="low",
            callback=self._out_callback,
        )

        self.mon_stream = None
        self.resampler_out_to_mon = None
        if mon_idx is not None and mon_idx != out_idx:
            try:
                mon_info = sd.query_devices(mon_idx, "output")
                mon_sr = int(mon_info["default_samplerate"])
                self.mon_block = int(round(mon_sr * chunk_10ms / 100.0))
                self.mon_stream = sd.OutputStream(
                    device=mon_idx,
                    samplerate=mon_sr,
                    channels=min(2, int(mon_info["max_output_channels"])),
                    dtype="float32",
                    latency="low",
                    callback=self._mon_callback,
                )
                if mon_sr != self.out_sr:
                    self.resampler_out_to_mon = tat.Resample(self.out_sr, mon_sr).to(self.device)
                self.mon_stream.start()
            except Exception as ex:
                emit({"event": "log", "msg": f"Monitor output skipped: {ex}"})
                self.mon_stream = None
                self.resampler_out_to_mon = None

        self.worker = threading.Thread(target=self._audio_loop, daemon=True)
        self.worker.start()

        self.in_stream.start()
        self.out_stream.start()
        emit({"event": "started", "in_sr": self.in_sr, "out_sr": self.out_sr, "chunk_ms": chunk_10ms * 10})

    def _audio_loop(self):
        max_fifo_out = self.out_block * 3
        max_fifo_mon = self.mon_block * 3

        while self.running:
            try:
                try:
                    mono_in = self.in_queue.get(timeout=0.25)
                except queue.Empty:
                    continue

                rms = float(np.sqrt(np.mean(mono_in ** 2) + 1e-12))
                in_db = 20.0 * math.log10(max(rms, 1e-7))

                # ALWAYS feed real mic audio into rolling context so word onsets are NEVER chopped!
                self.ring_in = np.roll(self.ring_in, -len(mono_in))
                self.ring_in[-len(mono_in):] = mono_in

                # Noise gate with 380 ms hangover hold (prevents cutting off Vietnamese consonants & tails!)
                if in_db >= self.noise_gate_db:
                    self.gate_hold_ms = 380.0
                else:
                    self.gate_hold_ms = max(0.0, self.gate_hold_ms - self.chunk_ms)
                gate_open = self.gate_hold_ms > 0.0

                t0 = time.perf_counter()

                if self.bypass or self.net_g is None:
                    if self.resampler_in_to_out is not None:
                        t_in = torch.from_numpy(mono_in).to(self.device)
                        out_mono = self.resampler_in_to_out(t_in).cpu().numpy()
                    else:
                        out_mono = mono_in
                    if len(out_mono) != self.out_block:
                        out_mono = np.resize(out_mono, self.out_block)
                    out_mono = np.clip(out_mono * float(self.output_gain), -0.98, 0.98)
                elif not gate_open:
                    if self.was_gate_open:
                        # Smooth fade-out using sola tail so closing the gate has zero click
                        out_mono = np.zeros(self.out_block, dtype=np.float32)
                        out_mono[:self.sola_samples] = self.sola_buf * self.fade_out
                        self.sola_buf[:] = 0.0
                    else:
                        out_mono = np.zeros(self.out_block, dtype=np.float32)
                else:
                    ring_t = torch.from_numpy(self.ring_in).to(self.device)
                    if self.resampler_in_to_16k is not None:
                        wav_t = self.resampler_in_to_16k(ring_t)
                    else:
                        wav_t = ring_t

                    ret_frames = self.chunk_frames_100hz + self.sola_frames_100hz + self.tail_frames_100hz + 2
                    skip_frames = max(0, self.total_frames_100hz - ret_frames)

                    with self.lock:
                        gen = self._infer_16k(wav_t, skip_head=skip_frames, return_length=ret_frames)
                        if self.model_sr != self.out_sr:
                            if self.resampler_model_to_out is None:
                                self.resampler_model_to_out = tat.Resample(self.model_sr, self.out_sr).to(self.device)
                            gen = self.resampler_model_to_out(gen)
                        gen_np = gen.cpu().numpy()

                    need_len = self.out_block + self.sola_samples + self.sola_search
                    if self.tail_samples_out > 0 and len(gen_np) > need_len + self.tail_samples_out:
                        gen_np = gen_np[:-self.tail_samples_out]
                    if len(gen_np) < need_len:
                        gen_np = np.pad(gen_np, (0, need_len - len(gen_np)))
                    else:
                        gen_np = gen_np[-need_len:]

                    search_end = min(len(gen_np) - self.sola_samples, self.sola_search)
                    best_off = 0
                    sb = self.sola_buf
                    sb_norm = float(np.sqrt(np.dot(sb, sb)) + 1e-8)
                    if search_end > 1 and sb_norm > 1e-5:
                        best_corr = -1e18
                        for off in range(0, search_end, 2):
                            seg = gen_np[off:off + self.sola_samples]
                            seg_norm = float(np.sqrt(np.dot(seg, seg)) + 1e-8)
                            corr = float(np.dot(seg, sb)) / (seg_norm * sb_norm)
                            if corr > best_corr:
                                best_corr = corr
                                best_off = off

                    aligned = gen_np[best_off:best_off + self.out_block + self.sola_samples]
                    if len(aligned) < self.out_block + self.sola_samples:
                        aligned = np.pad(aligned, (0, self.out_block + self.sola_samples - len(aligned)))

                    out_mono = aligned[:self.out_block].copy()
                    out_mono[:self.sola_samples] = (
                        out_mono[:self.sola_samples] * self.fade_in + self.sola_buf * self.fade_out
                    )
                    self.sola_buf = aligned[self.out_block:self.out_block + self.sola_samples].copy()

                    if self.rms_mix_rate > 0.0:
                        gen_rms = float(np.sqrt(np.mean(out_mono ** 2) + 1e-12))
                        if gen_rms > 1e-5:
                            target_rms = (rms ** self.rms_mix_rate) * (gen_rms ** (1.0 - self.rms_mix_rate))
                            scale = min(2.2, max(0.35, target_rms / gen_rms))
                            out_mono = out_mono * scale

                    out_mono = np.clip(out_mono * float(self.output_gain), -0.98, 0.98)

                self.was_gate_open = gate_open
                infer_ms = (time.perf_counter() - t0) * 1000.0
                self.last_infer_ms = infer_ms

                # Enqueue smoothly into non-blocking output callback FIFO
                with self.out_lock:
                    if len(self.out_fifo) == 0:
                        self.out_fifo = out_mono
                    else:
                        self.out_fifo = np.concatenate((self.out_fifo, out_mono))
                    if len(self.out_fifo) > max_fifo_out:
                        self.out_fifo = self.out_fifo[-max_fifo_out:]

                if self.mon_stream is not None:
                    if self.resampler_out_to_mon is not None:
                        t_mon = torch.from_numpy(out_mono).to(self.device)
                        mon_mono = self.resampler_out_to_mon(t_mon).cpu().numpy()
                    else:
                        mon_mono = out_mono
                    with self.mon_lock:
                        if len(self.mon_fifo) == 0:
                            self.mon_fifo = mon_mono
                        else:
                            self.mon_fifo = np.concatenate((self.mon_fifo, mon_mono))
                        if len(self.mon_fifo) > max_fifo_mon:
                            self.mon_fifo = self.mon_fifo[-max_fifo_mon:]

                now = time.time()
                if now - self.last_status_ts >= 0.25:
                    self.last_status_ts = now
                    out_rms = float(np.sqrt(np.mean(out_mono ** 2) + 1e-12))
                    out_db = 20.0 * math.log10(max(out_rms, 1e-7))
                    emit({
                        "event": "status",
                        "running": True,
                        "infer_ms": round(infer_ms, 1),
                        "input_db": round(in_db, 1),
                        "output_db": round(out_db, 1),
                        "bypass": self.bypass,
                    })
            except Exception as ex:
                if self.running:
                    emit({"event": "error", "msg": f"Audio loop error: {ex}"})
                break

    def stop(self):
        self.running = False
        for s in (self.in_stream, self.out_stream, self.mon_stream):
            if s is not None:
                try:
                    s.stop()
                    s.close()
                except Exception:
                    pass
        self.in_stream = None
        self.out_stream = None
        self.mon_stream = None
        emit({"event": "stopped"})


def main():
    tools_dir = sys.argv[1] if len(sys.argv) > 1 else os.getcwd()
    engine = RealtimeVoiceEngine(tools_dir)
    # Emit ready immediately (~0.2s) so audio devices populate instantaneously;
    # PyTorch CUDA 12.8 loads lazily on first load_model / start!
    emit({"event": "ready", "device": "cuda:0", "gpu": "CUDA 12.8 Ready", "torch": "lazy"})

    for line in sys.stdin:
        line = line.strip()
        if not line:
            continue
        try:
            msg = json.loads(line)
            cmd = msg.get("cmd", "")
            if cmd == "list_devices":
                engine.list_devices()
            elif cmd == "load_model":
                engine.load_voice_model(msg.get("pth", ""), msg.get("index", ""))
            elif cmd == "start":
                engine.start(msg)
            elif cmd == "update":
                with engine.lock:
                    if "pitch" in msg:
                        engine.pitch = float(msg["pitch"])
                    if "index_rate" in msg:
                        engine.index_rate = float(msg["index_rate"])
                    if "noise_gate_db" in msg:
                        engine.noise_gate_db = float(msg["noise_gate_db"])
                    if "output_gain" in msg:
                        engine.output_gain = float(msg["output_gain"])
                    if "bypass" in msg:
                        engine.bypass = bool(msg["bypass"])
            elif cmd == "stop":
                engine.stop()
            elif cmd == "quit":
                engine.stop()
                break
        except Exception as ex:
            emit({"event": "error", "msg": str(ex), "trace": traceback.format_exc()[-500:]})


if __name__ == "__main__":
    main()
