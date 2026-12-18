# Cơ chế Sao lưu & Khôi phục Cấu hình Màn hình (`DISPLAY_RECOVERY`)

Tài liệu này mô tả thiết kế kỹ thuật và hướng dẫn sử dụng hệ thống **Display Backup & Recovery** của WiredScreen nhằm bảo vệ tuyệt đối 2 màn hình vật lý trên cả máy công ty và máy cá nhân ở nhà.

---

## 1. Dữ liệu Được Lưu trong Display Topology Snapshot

Module [DisplayTopologySnapshotService.cs](../windows/WiredScreen.Display/DisplayTopologySnapshotService.cs) sử dụng trực tiếp **Windows CCD API (`GetDisplayConfigBufferSizes`, `QueryDisplayConfig`, `DisplayConfigGetDeviceInfo`)** kết hợp GDI/SHCore để ghi lại đầy đủ:

- **`machineFingerprintSha256`**: Mã băm một chiều SHA-256 gắn với định danh máy tính cục bộ — dùng để **khóa chéo máy**, đảm bảo không bao giờ lấy cấu hình màn hình của máy công ty áp nhầm lên máy ở nhà.
- **`topologyKind`**, **`physicalDisplayCount`**, **`virtualDisplayCount`**, **`primaryGdiDeviceName`**.
- Với từng đường dẫn hiển thị (`DisplayTopologyPathSnapshot`):
  - `gdiDeviceName` (ví dụ `\\.\DISPLAY1`, `\\.\DISPLAY2`)
  - `monitorDevicePath` & `adapterDevicePath`
  - `adapterLuid`, `sourceId`, `targetId`
  - `isPrimary`, `isVirtualDisplay`, `isManagedByWiredScreen`
  - `positionX`, `positionY`, `width`, `height`, `refreshRateHz`, `orientation`, `dpiScalePercent`.

Vị trí lưu trữ cục bộ: `.local/display-snapshots/*.display-snapshot.json` (**đã loại trừ khỏi Git** trong `.gitignore`).

---

## 2. Năm Chức năng Bảo vệ Cốt lõi trong `WiredScreen.Display`

1. **`SaveDisplaySnapshot`**: Chụp và lưu baseline sạch (`latest-clean-physical.display-snapshot.json`) khi hệ thống chỉ có các màn hình vật lý.
2. **`ValidateDisplaySnapshot`**: Kiểm tra phiên bản schema, đối chiếu `machineFingerprintSha256` khớp máy hiện tại, đảm bảo có ít nhất 1 màn hình vật lý chính hợp lệ.
3. **`CompareDisplayTopology`**: So sánh trạng thái hiện tại với baseline để phát hiện thay đổi màn hình chính, lệch độ phân giải/vị trí hoặc dư màn hình ảo.
4. **`DetectOrphanVirtualDisplay`**: Phát hiện màn hình ảo `MttVDD` vẫn còn tồn tại trên Windows Desktop khi WiredScreen không ở trong phiên phát hình mở rộng.
5. **`RestoreDisplayConfiguration(dryRun: true)`**: Mặc định chạy ở chế độ **Dry Run** chỉ lập kế hoạch khôi phục; khi thực thi thật trên máy ở nhà chỉ khôi phục lại tọa độ/độ phân giải/màn hình chính của các màn hình vật lý và tách màn hình ảo phụ.

---

## 3. Công cụ Dòng lệnh Độc lập `scripts/recovery/recover-display.ps1`

Script hoạt động độc lập ngay cả khi ứng dụng WPF chưa mở:

### 3.1. Lưu Snapshot 2 màn hình vật lý trước khi thử nghiệm
```powershell
powershell -ExecutionPolicy Bypass -File "scripts\recovery\recover-display.ps1" -SaveSnapshot
```

### 3.2. Kiểm tra chẩn đoán ở chế độ Dry Run (Mặc định — An toàn 100%)
```powershell
powershell -ExecutionPolicy Bypass -File "scripts\recovery\recover-display.ps1"
```

### 3.3. Tắt node màn hình ảo `Root\MttVDD` trên PC ở nhà (Cần PowerShell Admin khi truyền `-Apply`)
```powershell
powershell -ExecutionPolicy Bypass -File "scripts\recovery\recover-display.ps1" -DisableVirtualDisplay -Apply
```

### Các Hàng rào An toàn Cứng (Hard Guardrails) trong Script
- **Mặc định Dry Run**: Nếu không truyền cờ `-Apply`, script không bao giờ thực thi lệnh thay đổi hệ thống.
- **Bảo vệ GPU vật lý**: Tự động xếp mọi thiết bị có tiền tố `PCI\` hoặc tên chứa `AMD`, `Radeon`, `NVIDIA`, `GeForce`, `RTX`, `GTX`, `Intel` vào danh sách **GPU Vật lý Được Bảo vệ** — không bao giờ gọi `disable-device` lên chúng.
- **Khớp chính xác Hardware ID**: Chỉ nhận diện node có Hardware ID khớp `Root\MttVDD` hoặc `MttVDD`.
- **Không xóa Registry tự động, không gỡ driver khác, không nhận snapshot khác máy**.
