# Shuzuko Control

<p align="center">
  <img src="ShuzukoControl.App/Assets/logo.png" alt="Shuzuko Control Logo" width="128" />
</p>

<p align="center">
  <strong>All-in-One Windows PC Hardware Control Hub — Replace NZXT CAM, MSI Center / Mystic Light, Colorful iGameCenter &amp; Razer Synapse in a single lightweight native app.</strong>
</p>

<p align="center">
  <img src="https://img.shields.io/badge/.NET-8.0%20WPF-512BD4?style=flat-square&logo=dotnet" alt=".NET 8 WPF" />
  <img src="https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-0078D6?style=flat-square&logo=windows" alt="Windows x64" />
  <img src="https://img.shields.io/badge/Driver-Microsoft--Signed%20PawnIO-10B981?style=flat-square" alt="Signed PawnIO" />
  <img src="https://img.shields.io/badge/License-MIT-8B5CF6?style=flat-square" alt="MIT License" />
</p>

---

## ✨ Tính năng nổi bật / Key Features

- **🖥️ Dashboard Tổng quan thời gian thực**: Theo dõi nhiệt độ & công suất **CPU**, **GPU**, **Nước tản nhiệt Kraken Elite**, **RAM**, tốc độ thực (**RPM**) của bơm & toàn bộ quạt đang kết nối (tự động ẩn các cổng main trống 0 RPM).
- **🌀 Điều khiển Quạt & Tản nhiệt hợp nhất**:
  - Chọn nhanh 1 chạm cho cả dàn máy: **Yên tĩnh (Silent)**, **Cân bằng (Balanced)**, **Chơi Game (Gaming)**, **Mặc định BIOS (Auto)**.
  - Tùy chỉnh riêng từng cụm quạt (bơm Kraken, 3 quạt Rad NZXT, 6 quạt case MSI, 3 quạt GPU) bằng **tốc độ cố định** hoặc **đồ thị Fan Curve theo nhiệt độ** kéo-thả trực tiếp.
- **🌈 RGB Studio (Đồng bộ 9 quạt + Card đồ họa)**:
  - Bộ chọn màu trực quan **2D HSV kéo-thả** (kèm bảng màu nhanh & mã Hex).
  - Đồng bộ tức thì **3 quạt NZXT F120 RGB Core** (`0x2A 0x04`), **6 quạt case trên MSI Mystic Light** (`Protocol185`), và **Colorful RTX 5060 Ti Ultra W** (nhúng sẵn thư viện `Bundled iGameAPI`, hoạt động **100% độc lập** sau khi gỡ iGameCenter).
- **🖼️ Kraken Elite 360 LCD Studio (640×640 WinUSB)**:
  - Đẩy hình ảnh / GIF nền độ phân giải gốc **640×640** mượt mà không nhấp nháy qua WinUSB bulk.
  - **17+ giao diện mẫu** (bao gồm 5 phong cách **★ NZXT Pure** tối giản) kết hợp tùy chọn tự do **14 thông số sống** cho Ô 1 & Ô 2.
  - **Kéo-thả di chuyển & cuộn chuột phóng to/thu nhỏ** ảnh nền trực tiếp ngay trên khung xem trước hình tròn.
- **🎧 Điều khiển Tai nghe Razer Hammerhead V3 X HyperSpeed & Chuyển nguồn âm thanh tự động**:
  - Hiển thị `% pin` riêng **Tai Trái (L) & Tai Phải (R)** + nhận diện chính xác trạng thái **Đang đeo** hay **⚡ Đang sạc trong dock**.
  - **Tự động chuyển âm thanh Windows & Discord** (cắm dock 24/7): lấy tai nghe ra khỏi dock → tự chuyển Loa + Mic sang Razer Hammerhead; cất lại vào dock → tự trả về Loa ngoài + Mic rời (kèm tùy chọn tự chuyển khi mở game như `cs2` và nút chuyển nhanh 1 chạm).
  - Chuyển nhanh EQ phần cứng (**Game / Music / Movie / Custom**) và chỉnh trực tiếp **10 cần Equalizer** lưu thẳng vào chip tai nghe.
  - Bật/tắt **Không làm phiền (DND)**, **Cảm ứng chạm (Touch Gestures)** và hẹn giờ **Tự động tắt tiết kiệm pin** (`5–60 phút`).
- **🔋 Pin Chuột, Bàn phím & Tai nghe không dây + Nhắc sạc thông minh**:
  - Đọc trực tiếp `% pin` thực tế của **Logitech G Pro Wireless** (USB & Lightspeed 2.4GHz), **Xinmeng M75 Pro** (2.4GHz Dongle) và **Razer Hammerhead V3 X HyperSpeed** (L/R).
  - Hiển thị trên Dashboard, thanh tiêu đề, System Tray và đẩy **thông báo Windows nhắc cắm sạc** khi pin xuống dưới ngưỡng tùy chỉnh (`10%–30%`).
- **🎙️ Chuyển giọng AI trực tiếp (RVC v2 CUDA 12.8 — cho CS2 & Discord)**:
  - Đổi giọng nam sang nữ cực tự nhiên theo thời gian thực ngay trên **RTX 5060 Ti** (tải rời Python 3.11 + PyTorch CUDA 12.8 + ContentVec768 + giọng nữ mẫu 1 chạm vào `%APPDATA%` để giữ bộ cài nhẹ ~59 MB).
  - Hỗ trợ **cài Mic ảo VB-Cable 1 chạm**, tải nhanh 3 giọng nữ mẫu miễn phí (`Female Natural`, `Shiroko Anime`, `Girlfriend Soft`) hoặc nhập bất kỳ file `.pth`/`.zip` RVC v2 nào.
  - Tinh chỉnh trực tiếp **Pitch (Semitones)**, **Index Rate**, **Noise Gate**, **Output Gain** và nút **Chuyển nhanh Giọng nữ ↔ Giọng thật (Bypass)** ngay cả từ System Tray.
- **⌨️ Điều khiển toàn diện Bàn phím Xinmeng M75 Pro (2.4GHz & USB)**:
  - 20 chế độ LED RGB + đồng bộ màu chung với 9 quạt & RTX 5060 Ti, màn hình **TFT 128×128** (đồng bộ giờ Windows, nạp ảnh tĩnh/GIF động kèm kéo-thả & zoom), tô **LED từng phím**, **đổi phím 2 lớp (Top/Fn) & Macro phần cứng**, cài đặt tự ngủ/Debounce/khóa phím game.
- **🌐 Quản lý GoodbyeDPI an toàn (Mở chặn Steam & Web)**:
  - Tải rời bản chính chủ `ValdikSS/GoodbyeDPI` vào `%APPDATA%`, chạy ngầm không hiện cửa sổ CMD, lọc riêng theo danh sách tên miền (`--blacklist`) và tự tạm dừng + gỡ `WinDivert` chỉ khi chơi game Riot Vanguard (không dừng khi mở Steam/CS2).
- **🎨 Song giao diện & Song ngữ 100%**:
  - **CAM Dark** & **Ultra White** (tông trắng-hồng-tím khớp case trắng).
  - Chuyển đổi sạch sẽ **Tiếng Việt / English**, không đan xen.
- **🛡️ Sạch tuyệt đối với Windows Defender & Anti-Cheat**:
  - Sử dụng `LibreHardwareMonitorLib 0.9.6` + driver **PawnIO được Microsoft ký số chính thức** (không dùng WinRing0).

---

## 🛠️ Cấu hình phần cứng được hỗ trợ gốc / Verified Hardware

| Thành phần | Model thực tế | Giao thức điều khiển trong Shuzuko Control |
|---|---|---|
| **CPU** | Intel Core i5-14400F | LibreHardwareMonitor + Signed PawnIO |
| **Mainboard** | MSI B760M GAMING PLUS WIFI DDR4 | USB HID `1462:7D99` (Mystic Light Protocol185) + Super I/O PWM |
| **GPU** | Colorful iGame GeForce RTX 5060 Ti Ultra W OC 8GB-V | Bundled `iGameAPI` (EasyCalc / GCard — không cần cài iGameCenter) |
| **AIO Cooler** | NZXT Kraken Elite 360 RGB White | USB `1E71:300C` (WinUSB Bulk 640×640 LCD + HID Pump/Fan/Liquid) |
| **NZXT RGB Hub** | 3× NZXT F120 RGB Core | USB HID `1E71:2012` (3-channel 64-byte `0x2A 0x04`) |
| **Case Fans** | 6× Jungle Leopard Interstellar V2 | MSI `SYS_FAN2` PWM + MSI Mystic Light ARGB |
| **Mouse** | Logitech G Pro Wireless | USB HID++ 2.0 (`046D:C088` Wired / `046D:C539` Lightspeed) |
| **Keyboard** | Xinmeng M75 Pro | USB 2.4GHz Dongle (`05AC:024F` 33-byte SONiX HID) |
| **Earbuds** | Razer Hammerhead V3 X HyperSpeed | USB HID `1532:0A64` (`protocol40` 64-byte Feature Report: L/R Battery, 10-Band EQ, DND, Gestures, Auto-Off) |

---

## 📦 Tải về & Cài đặt / Download & Install

1. Vào mục **[Releases](https://github.com/Shuzukochan/ShuzukoControl/releases/latest)** và tải file **`ShuzukoControl-Setup.exe`**.
2. Chạy **`ShuzukoControl-Setup.exe`** → chọn **Next → Install**.
   - Bộ cài đã đóng gói sẵn **.NET 8 Desktop Runtime**, driver **PawnIO** và thư viện **Colorful GPU LED** — chỉ cần chạy 1 file duy nhất!
   - Có tùy chọn tạo Shortcut Desktop và **Tự khởi động cùng Windows**.
3. Sau khi cài đặt xong, bạn có thể gỡ hoàn toàn **NZXT CAM**, **MSI Center** và **Colorful iGameCenter**.

---

## 🏗️ Tự build từ mã nguồn / Build from Source

Yêu cầu: **.NET 8 SDK (Windows x64)** và **Inno Setup 6** (nếu muốn đóng gói file Setup).

```powershell
# 1. Build Release
dotnet build ShuzukoControl.sln -c Release

# 2. Publish bản độc lập win-x64
dotnet publish ShuzukoControl.App\ShuzukoControl.App.csproj -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -o ShuzukoControl.App\bin\Publish\win-x64

# 3. Đóng gói file cài đặt dist\ShuzukoControl-Setup.exe
ISCC.exe Installer\ShuzukoControl.iss
```

---

## 📁 Cấu trúc dự án / Project Structure

```text
ShuzukoControl/
├── ShuzukoControl.Core/      # Drivers trực tiếp (Kraken WinUSB/HID, NZXT RGB, MSI HID, Colorful GPU, Pin chuột/phím)
├── ShuzukoControl.App/       # Ứng dụng WPF (.NET 8), Themes (CAM Dark / Ultra White), Song ngữ VI/EN
├── ShuzukoControl.Probe/     # Công cụ CLI chẩn đoán nhanh toàn bộ phần cứng
└── Installer/                # Script Inno Setup đóng gói ShuzukoControl-Setup.exe
```

---

<p align="center">Made with ❤️ for <strong>Shuzuko</strong>'s personal PC build.</p>
