using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using AppBaiDoXeThongMinh.database;
using AppBaiDoXeThongMinh.Models;

namespace AppBaiDoXeThongMinh.Views
{
    public partial class FormCheckIn : Form
    {
        private static readonly string[] ImageExtensions = { ".jpg", ".jpeg", ".png", ".bmp", ".gif" };
        
        private static readonly bool ConfirmRecognizedPlate = false;
        
        private readonly AppDbContext _db;
        private readonly CultureInfo _viCulture = new CultureInfo("vi-VN");
        private readonly int _currentShiftId;
        private List<PriceConfig> _prices = new();
        private bool _busy;

        public FormCheckIn(int shiftId = 1)
        {
            InitializeComponent();
            _db = new AppDbContext();
            _currentShiftId = shiftId;
            InitializeData();
            RegisterEvents();
        }
        

        private void InitializeData()
        {
            cboVehicleType.DataSource = _db.PriceConfigs.ToList();
            cboVehicleType.DisplayMember = "VehicleType";
            cboVehicleType.ValueMember = "ConfigId";

            dgvParkedVehicles.AutoGenerateColumns = false;
            LoadParkedVehicles();
            UpdateStatistics();

            tmrClock.Interval = 1000;
            tmrClock.Start();
            lblClock.Text = DateTime.Now.ToString("HH:mm:ss - dd/MM/yyyy");
        }

        private void RegisterEvents()
        {
            tmrClock.Tick += (s, e) => lblClock.Text = DateTime.Now.ToString("HH:mm:ss - dd/MM/yyyy");
            
            // Nhập ảnh: nút chọn ảnh, bấm vào khung ảnh, hoặc kéo thả file vào form
            btnChooseImage.Click += async (s, e) => await ChooseImageAsync();
            picPlate.Click += async (s, e) => await ChooseImageAsync();
            lblDropHint.Click += async (s, e) => await ChooseImageAsync();

            foreach (System.Windows.Forms.Control c in new System.Windows.Forms.Control[] { this, picPlate, lblDropHint })
            {
                c.AllowDrop = true;
                c.DragEnter += OnDragEnter;
                c.DragDrop += OnDragDrop;
            }

            txtSearch.TextChanged += (s, e) => LoadParkedVehicles(txtSearch.Text);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.F1)
            {
                _ = ChooseImageAsync();
                return true;
            }
            if (keyData == Keys.F3 && cboVehicleType.Items.Count > 0)
            {
                cboVehicleType.SelectedIndex = (cboVehicleType.SelectedIndex + 1) % cboVehicleType.Items.Count;
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void SetStatus(Color background, string text)
        {
            pnlInputStatus.BackColor = background;
            lblResultStatus.BackColor = background;
            lblResultStatus.ForeColor = background == Color.Gold || background == Color.LightGray
                ? Color.Black
                : Color.White;
            lblResultStatus.Text = text;
        }
        
        //  Nhập ảnh
        private async Task ChooseImageAsync()
        {
            if (_busy) return;

            using var dialog = new OpenFileDialog
            {
                Title = "Chọn ảnh xe vào",
                Filter = "Ảnh (*.jpg;*.jpeg;*.png;*.bmp)|*.jpg;*.jpeg;*.png;*.bmp|Tất cả tệp (*.*)|*.*"
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;

            await ProcessImageAsync(dialog.FileName);
        }

        private void OnDragEnter(object? sender, DragEventArgs e)
        {
            e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true
                ? DragDropEffects.Copy
                : DragDropEffects.None;
        }

        private async void OnDragDrop(object? sender, DragEventArgs e)
        {
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
                await ProcessImageAsync(files[0]);
        }

        //Hiển thị ảnh → nhận diện biển số → tự động lưu xe vào
        private async Task ProcessImageAsync(string imagePath)
        {
            if (_busy) return;

            if (!ImageExtensions.Contains(Path.GetExtension(imagePath).ToLowerInvariant()))
            {
                SetStatus(Color.Crimson, "TỆP KHÔNG PHẢI ẢNH (JPG, PNG, BMP)");
                return;
            }

            _busy = true;
            SetBusy(true);
            try
            {
                if (!ShowPreview(imagePath)) return;

                lblPlateResult.Text = "...";
                lblTicketInfo.Text = "Mã vé: —";
                SetStatus(Color.Gold, "ĐANG NHẬN DIỆN BIỂN SỐ...");

                string? plate = null;
                try
                {
                    plate = await PlateRecognizer.RecognizeAsync(imagePath);
                }
                catch (Exception e)
                {
                    // Lỗi OCR (thiếu gói ngôn ngữ, ảnh hỏng...) => chuyển sang nhập tay bên dưới
                    // Hiển thị chi tiết lỗi OCR (bao gồm cả InnerException nếu có)
                    string errorDetail = e.InnerException != null 
                        ? $"{e.Message}\nChi tiết: {e.InnerException.Message}" 
                        : e.Message;

                    MessageBox.Show($"Lỗi khi chạy OCR:\n\n{errorDetail}\n\nStackTrace:\n{e.StackTrace}", 
                        "Debug Lỗi OCR", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }

                if (plate == null || ConfirmRecognizedPlate)
                {
                    SetStatus(Color.Gold, plate == null
                        ? "KHÔNG NHẬN DIỆN ĐƯỢC BIỂN SỐ – VUI LÒNG NHẬP TAY"
                        : "XÁC NHẬN BIỂN SỐ");
                    plate = PromptPlate(plate);
                }

                if (string.IsNullOrWhiteSpace(plate) || NormalizePlate(plate).Length < 4)
                {
                    lblPlateResult.Text = "—";
                    SetStatus(Color.LightGray, "ĐÃ HỦY – CHƯA LƯU XE");
                    return;
                }

                lblPlateResult.Text = plate;
                CheckInVehicle(plate);
            }
            catch (Exception ex)
            {
                _db.ChangeTracker.Clear();
                SetStatus(Color.Crimson, "LỖI – CHƯA LƯU XE");
                MessageBox.Show($"Không thể ghi nhận xe vào.\n\nChi tiết: {ex.Message}",
                    "Lỗi", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                _busy = false;
                SetBusy(false);
            }
        }

        private bool ShowPreview(string imagePath)
        {
            try
            {
                // Nạp vào bộ nhớ để không khóa file ảnh gốc
                using var fs = new FileStream(imagePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var img = Image.FromStream(fs);
                var old = picPlate.Image;
                picPlate.Image = new Bitmap(img);
                old?.Dispose();
                lblDropHint.Visible = false;
                return true;
            }
            catch
            {
                SetStatus(Color.Crimson, "KHÔNG ĐỌC ĐƯỢC ẢNH");
                return false;
            }
        }
        
        //Hộp thoại nhập/sửa biển số khi OCR không đọc được
        private string? PromptPlate(string? suggestion)
        {
            using var form = new Form
            {
                Text = "Nhập biển số xe",
                StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MinimizeBox = false,
                MaximizeBox = false,
                ClientSize = new Size(420, 150)
            };
            var label = new Label
            {
                Text = "Biển số xe (nhìn từ ảnh vừa chọn):",
                Location = new Point(15, 15),
                AutoSize = true
            };
            var textBox = new TextBox
            {
                Text = suggestion ?? "",
                Font = new Font("Segoe UI", 18F, FontStyle.Bold),
                CharacterCasing = CharacterCasing.Upper,
                TextAlign = HorizontalAlignment.Center,
                Location = new Point(15, 42),
                Size = new Size(390, 40)
            };
            var ok = new Button { Text = "Lưu xe vào", DialogResult = DialogResult.OK, Location = new Point(215, 100), Size = new Size(110, 32) };
            var cancel = new Button { Text = "Hủy", DialogResult = DialogResult.Cancel, Location = new Point(335, 100), Size = new Size(70, 32) };
            form.Controls.AddRange(new System.Windows.Forms.Control[] { label, textBox, ok, cancel });
            form.AcceptButton = ok;
            form.CancelButton = cancel;

            return form.ShowDialog(this) == DialogResult.OK ? textBox.Text.Trim().ToUpper() : null;
        }
        
        //  Ghi nhận xe vào
        private void CheckInVehicle(string licensePlate)
        {
            string plateKey = NormalizePlate(licensePlate);

            // Tìm xe theo biển số (bỏ qua dấu '-', '.', khoảng trắng)
            var vehicle = _db.Vehicles.AsEnumerable()
                .FirstOrDefault(v => NormalizePlate(v.LicensePlate) == plateKey);
            int vehicleId = vehicle?.VehicleId ?? -1;

            if (_db.Tickets.Any(t => t.Status == TicketStatus.Inparking && t.VehicleId == vehicleId))
            {
                SetStatus(Color.Crimson, "XE NÀY ĐANG GỬI TRONG BÃI!");
                MessageBox.Show($"Biển số [{licensePlate}] đang gửi trong bãi!", "Cảnh báo trùng lặp",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            // Xe đã có trong hệ thống thì dùng đúng loại xe đã đăng ký, bỏ qua lựa chọn ở ô Loại xe
            var selectedPrice = cboVehicleType.SelectedItem as PriceConfig;
            if (vehicle != null)
            {
                var registered = _prices.FirstOrDefault(p => p.VehicleType == vehicle.VehicleType);
                if (registered != null)
                {
                    selectedPrice = registered;
                    cboVehicleType.SelectedItem = registered;
                }
            }
            if (selectedPrice == null)
            {
                SetStatus(Color.Crimson, "CHƯA CÓ CẤU HÌNH GIÁ CHO LOẠI XE NÀY");
                return;
            }

            // Vé tháng còn hiệu lực?
            bool hasMonthlyPass = _db.MonthlySubscribers
                .Where(m => m.IsActive && m.EndDate >= DateTime.Today)
                .AsEnumerable()
                .Any(m => NormalizePlate(m.LicensePlate) == plateKey);

            // Chỗ đỗ trống đúng loại xe (cột ParkingSlotId trong database không cho phép null)
            var freeSlot = _db.ParkingSlots
                .Where(s => !s.IsOccupied && s.AllowedVehicleType == selectedPrice.VehicleType)
                .OrderBy(s => s.SlotId)
                .FirstOrDefault();
            if (freeSlot == null)
            {
                SetStatus(Color.Crimson, $"HẾT CHỖ ĐỖ CHO {VehicleName(selectedPrice.VehicleType).ToUpper()}");
                MessageBox.Show($"Hiện không còn chỗ đỗ trống cho {VehicleName(selectedPrice.VehicleType)}.",
                    "Hết chỗ", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            Ticket ticket;
            using (var tx = _db.Database.BeginTransaction())
            {
                if (vehicle == null)
                {
                    vehicle = new Vehicle { LicensePlate = licensePlate, VehicleType = selectedPrice.VehicleType };
                    _db.Vehicles.Add(vehicle);
                    _db.SaveChanges();
                }

                ticket = new Ticket
                {
                    TicketCode = "TMP" + Guid.NewGuid().ToString("N")[..20],   // mã tạm, thay bằng VE-<id> ngay sau đó
                    VehicleId = vehicle.VehicleId,
                    PriceConfigId = selectedPrice.ConfigId,
                    ParkingSlotId = freeSlot.SlotId,
                    EntryTime = DateTime.Now,
                    Status = TicketStatus.Inparking,
                    IsMonthly = hasMonthlyPass
                };
                _db.Tickets.Add(ticket);
                _db.SaveChanges();   // database cấp TicketId tự tăng

                ticket.TicketCode = BuildTicketCode(ticket.TicketId);
                freeSlot.IsOccupied = true;
                freeSlot.CurrentVehicleID = vehicle.VehicleId;
                _db.SaveChanges();

                tx.Commit();
            }

            lblPlateResult.Text = licensePlate;
            lblTicketInfo.Text = $"Mã vé: {ticket.TicketCode}\r\n" +
                                 $"Vị trí: {freeSlot.SlotName} (Khu {freeSlot.Zone})" +
                                 (hasMonthlyPass ? "   •   VÉ THÁNG" : "");
            SetStatus(Color.FromArgb(40, 167, 69), "ĐÃ LƯU XE VÀO – MỞ BARRIER");

            LoadParkedVehicles(txtSearch.Text);
            UpdateStatistics();
        }

        // Mã vé
        private string BuildTicketCode(int ticketId)
        {
            string code = "VE-" + ticketId.ToString("D4");
            if (!_db.Tickets.Any(t => t.TicketCode == code && t.TicketId != ticketId)) return code;

            int n = 1;
            string candidate;
            do
            {
                candidate = $"{code}-{n++}";
            } while (_db.Tickets.Any(t => t.TicketCode == candidate));
            return candidate;
        }
        
        private void LoadParkedVehicles(string keyword = "")
        {
            var query = _db.Tickets
                .Where(t => t.Status == TicketStatus.Inparking)
                .OrderByDescending(t => t.EntryTime)
                .AsQueryable();

            if (!string.IsNullOrWhiteSpace(keyword))
            {
                string key = keyword.Trim().ToUpper();
                query = query.Where(t => t.TicketCode.Contains(key) || t.Vehicle.LicensePlate.Contains(key));
            }

            dgvParkedVehicles.DataSource = query.Select(t => new
            {
                t.TicketId,
                t.TicketCode,
                t.Vehicle.LicensePlate,
                VehicleType = t.Vehicle != null ? (VehicleType?)t.Vehicle.VehicleType : null,
                t.EntryTime
            })
            .AsEnumerable()
            .Select(t => new
            {
                Id = t.TicketId,
                CardCode = t.TicketCode,
                t.LicensePlate,
                VehicleType = VehicleName(t.VehicleType),
                CheckInTime = t.EntryTime.ToString("dd/MM/yyyy HH:mm")
            })
            .ToList();
        }

        private void UpdateStatistics()
        {
            try
            {
                int parkedCount = _db.Tickets.Count(t => t.Status == TicketStatus.Inparking);
                decimal todayRevenue = _db.Invoices
                    .Where(i => i.PaymentDate.Date == DateTime.Today)
                    .Sum(i => (decimal?)i.TotalAmount) ?? 0m;

                lblStats.Text = string.Format(_viCulture, "Đang gửi: {0} xe | Doanh thu: {1:N0} đ", parkedCount, todayRevenue);
            }
            catch (Exception e)
            {
                lblStats.Text = "Không thể tải thống kê: " + e.Message;
            }
            
        }

        private void SetBusy(bool busy)
        {
            btnChooseImage.Enabled = !busy;
            cboVehicleType.Enabled = !busy;
            UseWaitCursor = busy;
        }
        
        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _db.Dispose();
            base.OnFormClosed(e);
        }

        private static string VehicleName(VehicleType? type) =>
            type == VehicleType.Car ? "Ô tô" : type == VehicleType.Motorbike ? "Xe máy" : "";
        
        private static string NormalizePlate(string? plate)
        {
            if (string.IsNullOrWhiteSpace(plate)) return string.Empty;
            return Regex.Replace(plate, @"[^a-zA-Z0-9]", "").ToUpper();
        }
    }
}