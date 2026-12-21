using System.Globalization;
using System.Text.RegularExpressions;
using AppBaiDoXeThongMinh.database;
using AppBaiDoXeThongMinh.Models;
using Microsoft.EntityFrameworkCore;

namespace AppBaiDoXeThongMinh.Views
{
    public partial class FormCheckOut : Form
    {
        private static readonly string[] ImageExtensions = { ".jpg", ".jpeg", ".png", ".bmp", ".gif" };
        
        private readonly AppDbContext _db;
        private readonly CultureInfo _viCulture = new CultureInfo("vi-VN");
        private readonly int _currentUserId;
        private readonly int _currentShiftId;
        private Ticket _activeTicket;
        private bool _isLostCardMode;
        private bool _busy;
        private readonly RadioButton _rdoCash = new();
        private readonly RadioButton _rdoTransfer = new();
        private string _paymentMethod = "Tiền mặt";

        public FormCheckOut(int userId)
        {
            InitializeComponent();
            _db = new AppDbContext();
            _currentUserId = userId;
            _currentShiftId = FindShiftId();

            InitializeData();
            SetupPaymentMethodButtons();
            RegisterEvents();
        }

        private int FindShiftId()
        {
            var activeShift = _db.Shifts
                .Where(s => s.UserId == _currentUserId && (s.EndDate == null || s.EndDate == DateTime.MinValue))
                .OrderByDescending(s => s.StartDate)
                .FirstOrDefault();

            return activeShift != null ? activeShift.ShiftId : -1;
        }

        private void InitializeData()
        {
            dgvParkedVehicles.AutoGenerateColumns = false;
            LoadParkedVehicles();
            UpdateStatistics();
            ResetCheckOutLane();

            tmrClock.Interval = 1000;
            tmrClock.Start();
            lblClock.Text = DateTime.Now.ToString("HH:mm:ss - dd/MM/yyyy");
        }

        private void RegisterEvents()
        {
            tmrClock.Tick += (_, _) => lblClock.Text = DateTime.Now.ToString("HH:mm:ss - dd/MM/yyyy");

            // Nhập ảnh xe ra: nút chọn ảnh, bấm vào khung ảnh, hoặc kéo thả file vào form
            btnChooseImage.Click += async (_, _) => await ChooseImageAsync();
            picPlate.Click += async (_, _) => await ChooseImageAsync();
            lblDropHint.Click += async (_, _) => await ChooseImageAsync();
            
            foreach (Control c in new Control[] { this, picPlate, lblDropHint })
            {
                c.AllowDrop = true;
                c.DragEnter += OnDragEnter;
                c.DragDrop += OnDragDrop;
            }

            btnCheckOut.Click += (_, _) => ExecuteCheckOut();
            btnLoadLostCard.Click += (_, _) => LoadTicketFromGrid(isLostCard: true);
            dgvParkedVehicles.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) LoadTicketFromGrid(isLostCard: false); };
            txtSearch.TextChanged += (_, _) => LoadParkedVehicles(txtSearch.Text);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.F1)
            {
                _ = ChooseImageAsync();
                return true;
            }
            if (keyData == Keys.F2)
            {
                ExecuteCheckOut();
                return true;
            }
            if (keyData == Keys.F5)
            {
                LoadTicketFromGrid(isLostCard: true);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        //  Nhập ảnh xe ra -> nhận diện biển số -> tìm vé
        private async Task ChooseImageAsync()
        {
            if (_busy) return;

            using var dialog = new OpenFileDialog
            {
                Title = "Chọn ảnh xe ra",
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
        
        //Hiển thị ảnh → nhận diện biển số → tìm vé đang gửi → hiện phí để xác nhận thu tiền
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

                ClearTicketInfo();
                SetStatus(Color.Gold, "ĐANG NHẬN DIỆN BIỂN SỐ...");

                string? plate = null;
                try
                {
                    plate = await PlateRecognizer.RecognizeAsync(imagePath);
                }
                catch
                {
                    // Lỗi OCR (thiếu gói ngôn ngữ, ảnh hỏng...) => chuyển sang nhập tay bên dưới
                }

                if (plate == null)
                {
                    SetStatus(Color.Gold, "KHÔNG NHẬN DIỆN ĐƯỢC BIỂN SỐ – VUI LÒNG NHẬP TAY");
                    plate = PromptPlate(null);
                }

                if (string.IsNullOrWhiteSpace(plate) || NormalizePlate(plate).Length < 4)
                {
                    SetStatus(Color.LightGray, "ĐÃ HỦY – CHƯA CÓ XE Ở LÀN RA");
                    return;
                }

                lblPlateResult.Text = plate;
                var ticket = FindTicketByPlate(plate);

                // Không thấy vé: cho phép sửa lại biển số một lần (phòng OCR đọc sai 1 ký tự)
                if (ticket == null)
                {
                    var retry = MessageBox.Show(
                        $"Không tìm thấy xe đang gửi với biển số [{plate}].\nBạn có muốn kiểm tra/sửa lại biển số không?",
                        "Không tìm thấy xe", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (retry == DialogResult.Yes)
                    {
                        string? fixedPlate = PromptPlate(plate);
                        if (!string.IsNullOrWhiteSpace(fixedPlate))
                        {
                            plate = fixedPlate;
                            lblPlateResult.Text = plate;
                            ticket = FindTicketByPlate(plate);
                        }
                    }
                }

                if (ticket == null)
                {
                    SetStatus(Color.Crimson, $"KHÔNG TÌM THẤY XE ĐANG GỬI VỚI BIỂN SỐ {plate}");
                    return;
                }

                BindTicketToUI(ticket, isLostCard: false);
            }
            catch (Exception ex)
            {
                _db.ChangeTracker.Clear();
                SetStatus(Color.Crimson, "LỖI – CHƯA XỬ LÝ ĐƯỢC XE RA");
                ShowError("Không thể xử lý ảnh xe ra", ex);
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
        
        //Hộp thoại nhập/sửa biển số khi OCR không đọc được hoặc đọc sai
        private string? PromptPlate(string? suggestion)
        {
            using var form = new Form
            {
                Text = "Nhập biển số xe ra",
                StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MinimizeBox = false,
                MaximizeBox = false,
                ClientSize = new Size(420, 150)
            };
            var label = new Label
            {
                Text = "Biển số xe ra (nhìn từ ảnh vừa chọn):",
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
            var ok = new Button { Text = "Tìm vé", DialogResult = DialogResult.OK, Location = new Point(215, 100), Size = new Size(110, 32) };
            var cancel = new Button { Text = "Hủy", DialogResult = DialogResult.Cancel, Location = new Point(335, 100), Size = new Size(70, 32) };
            form.Controls.AddRange(new Control[] { label, textBox, ok, cancel });
            form.AcceptButton = ok;
            form.CancelButton = cancel;

            return form.ShowDialog(this) == DialogResult.OK ? textBox.Text.Trim().ToUpper() : null;
        }
        
        private Ticket? FindTicketByPlate(string plate)
        {
            string key = NormalizePlate(plate);
            var vehicleIds = _db.Vehicles.AsEnumerable()
                .Where(v => NormalizePlate(v.LicensePlate) == key)
                .Select(v => v.VehicleId)
                .ToList();
            if (vehicleIds.Count == 0) return null;

            return _db.Tickets
                .Include(t => t.Vehicle)
                .Include(t => t.PriceConfig)
                .Include(t => t.ParkingSlot)
                .Where(t => vehicleIds.Contains(t.VehicleId) && t.Status != TicketStatus.CheckedOut)
                .OrderByDescending(t => t.EntryTime)
                .FirstOrDefault();
        }
        
        private void LoadTicketFromGrid(bool isLostCard)
        {
            if (dgvParkedVehicles.CurrentRow == null)
            {
                MessageBox.Show("Vui lòng chọn một xe trong danh sách bên dưới!", "Chưa chọn xe", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            
            var cellValue = dgvParkedVehicles.CurrentRow.Cells["colId"].Value;
            if (cellValue == null || cellValue == DBNull.Value || !int.TryParse(cellValue.ToString(), out int ticketId))
            {
                MessageBox.Show("Dòng được chọn không hợp lệ!", "Lỗi dữ liệu", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            
            var ticket = _db.Tickets
                .Include(t => t.Vehicle)
                .Include(t => t.PriceConfig)
                .Include(t => t.ParkingSlot)
                .FirstOrDefault(t => t.TicketId == ticketId);

            if (ticket != null)
            {
                BindTicketToUI(ticket, isLostCard: isLostCard);
            }
        }

        private void BindTicketToUI(Ticket ticket, bool isLostCard)
        {
            _activeTicket = ticket;
            _isLostCardMode = isLostCard;

            lblPlateResult.Text = ticket.Vehicle?.LicensePlate ?? "-";
            
            TimeSpan stay = DateTime.Now - ticket.EntryTime;
            lblTicketInfo.Text = $"Mã vé: {ticket.TicketCode}\r\n" +
                                 $"Giờ vào: {ticket.EntryTime:dd/MM/yyyy HH:mm}\r\n" +
                                 $"Đã gửi: {(int)stay.TotalHours}h {stay.Minutes}m" +
                                 (ticket.IsMonthly ? "\r\nVÉ THÁNG" : "");
            
            decimal fee = CalculateParkingFee(ticket, isLostCard);
            
            if (ticket.IsMonthly && !isLostCard)
            {
                lblFee.Text = "0 VNĐ (VÉ THÁNG)";
            }
            else
            {
                lblFee.Text = string.Format(_viCulture, "{0:N0} VNĐ ", fee);
            }
            

            bool needPayment = fee > 0;
            _rdoCash.Enabled = needPayment;
            _rdoTransfer.Enabled = needPayment;
            if (!needPayment) _rdoCash.Checked = true;
            
            if (_isLostCardMode)
                SetStatus(Color.Gold, "MẤT THẺ – ĐÃ CỘNG PHÍ MẤT VÉ. NHẤN F2 ĐỂ XÁC NHẬN THU TIỀN VÀ MỞ BARRIER!");
            else
                SetStatus(Color.FromArgb(40, 167, 69), "ĐÃ TÌM THẤY VÉ – NHẤN F2 ĐỂ XÁC NHẬN THU TIỀN VÀ MỞ BARRIER!");
        }

        private string NormalizePlate(string? plate)
        {
            if (string.IsNullOrWhiteSpace(plate)) return string.Empty;
            return Regex.Replace(plate, @"[^a-zA-Z0-9]", "").ToUpper();
        }

        private decimal CalculateParkingFee(Ticket ticket, bool isLostCard)
        {
            decimal basePrice = ticket.IsMonthly
                ? 0m
                : Invoice.CalculateParkingFee(ticket.EntryTime, DateTime.Now, ticket.PriceConfig);
            decimal lostCardFee = isLostCard ? (ticket.PriceConfig?.LostTicketFee ?? 0m) : 0m;
            return basePrice + lostCardFee;
        }
        private void ExecuteCheckOut() 
        { 
            if (_activeTicket == null) 
            {
                MessageBox.Show("Chưa có thông tin xe ở Làn Ra!", "Thông báo", MessageBoxButtons.OK, MessageBoxIcon.Information); 
                return; 
            }
            
            if (_currentShiftId == -1) 
            { 
                MessageBox.Show("Đang ở ngoài ca trực!", "Thông báo", MessageBoxButtons.OK, MessageBoxIcon.Information); 
                return; 
            }

            try
            {
                _db.Entry(_activeTicket).Reload();
                if (_activeTicket.Status == TicketStatus.CheckedOut)
                {
                    MessageBox.Show("Xe này đã ra khỏi bãi trước đó.", "Thông báo",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    LoadParkedVehicles(txtSearch.Text);
                    UpdateStatistics();
                    ResetCheckOutLane();
                    return;
                }
                
                DateTime checkOutTime = DateTime.Now; 
                decimal totalAmount = CalculateParkingFee(_activeTicket, _isLostCardMode);
                
                if (_paymentMethod == "Chuyển khoản" && totalAmount > 0) 
                { 
                    if (!ShowTransferQrDialog(totalAmount, _activeTicket.TicketCode))
                        return;
                }
                
                _activeTicket.ExitTime = checkOutTime; 
                _activeTicket.Status = TicketStatus.CheckedOut;
                
                if (_activeTicket.ParkingSlot != null) 
                { 
                    _activeTicket.ParkingSlot.IsOccupied = false; 
                    _activeTicket.ParkingSlot.CurrentVehicleID = null; 
                }
                
                PaymantMethodType selectedMethod = _paymentMethod == "Tiền mặt" 
                    ? PaymantMethodType.Cash 
                    : Enum.GetValues(typeof(PaymantMethodType))
                        .Cast<PaymantMethodType>()
                        .FirstOrDefault(m => m != PaymantMethodType.Cash);


                var invoice = new Invoice 
                { 
                    TicketId = _activeTicket.TicketId, 
                    LicensePlate = _activeTicket.Vehicle.LicensePlate, 
                    CheckInTime = _activeTicket.EntryTime, 
                    CheckOutTime = checkOutTime, 
                    PaymentMethod = selectedMethod, 
                    CreatedBy = _currentUserId,
                    ShiftId = _currentShiftId, 
                    TotalAmount = totalAmount, 
                    PaymentDate = checkOutTime, 
                    IsMonthlyFree = _activeTicket.IsMonthly 
                };
                if (_paymentMethod == "Chuyển khoản" && totalAmount > 0)
                {
                    if (!ShowTransferQrDialog(totalAmount, _activeTicket.TicketCode))
                        return;
                }
                
                _activeTicket.TotalAmount = totalAmount; 
                _activeTicket.InvoiceId = invoice.InvoiceId; 
                _db.Invoices.Add(invoice); 
                _db.SaveChanges();
            }
            catch (Exception e)
            {
                Console.WriteLine(e);
                throw;
            }
            LoadParkedVehicles(txtSearch.Text); 
            UpdateStatistics(); 
            ResetCheckOutLane();
        }

        private void ClearTicketInfo()
        {
            _activeTicket = null;
            _isLostCardMode = false;
            lblPlateResult.Text = "—";
            lblTicketInfo.Text = "Mã vé: —";
            lblFee.Text = "0 VNĐ";
        }

        private void ResetCheckOutLane()
        {
            ClearTicketInfo();

            var old = picPlate.Image;
            picPlate.Image = null;
            old?.Dispose();
            lblDropHint.Visible = true;
            
            SetStatus(Color.LightGray, "SẴN SÀNG – CHỌN ẢNH XE RA");
            
            _rdoCash.Checked = true;
            _rdoCash.Enabled = true;
            _rdoTransfer.Enabled = true;
        }
        
        private void SetStatus(Color background, string text)
        {
            lblMatchStatus.BackColor = background;
            lblMatchStatus.ForeColor = background == Color.Gold || background == Color.LightGray
                ? Color.Black
                : Color.White;
            lblMatchStatus.Text = text;
        }
        
        private void SetBusy(bool busy)
        {
            btnChooseImage.Enabled = !busy;
            btnCheckOut.Enabled = !busy;
            btnLoadLostCard.Enabled = !busy;
            UseWaitCursor = busy;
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
            int parkedCount = _db.Tickets.Count(t => t.Status == TicketStatus.Inparking);
            decimal todayRevenue = _db.Invoices
                .Where(i => i.PaymentDate.Date == DateTime.Today)
                .Sum(i => (decimal?)i.TotalAmount) ?? 0m;

            lblStats.Text = string.Format(_viCulture, "Đang gửi: {0} xe | Doanh thu: {1:N0} đ", parkedCount, todayRevenue);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _db.Dispose();
            base.OnFormClosed(e);
        }
        
        private static void ShowError(string message, Exception ex)
        {
            MessageBox.Show($"{message}.\n\nChi tiết: {ex.Message}",
                "Lỗi", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        
        private void SetupPaymentMethodButtons()
        {
            _rdoCash.Appearance = Appearance.Button;
            _rdoCash.Text = "Tiền mặt";
            _rdoCash.TextAlign = ContentAlignment.MiddleCenter;
            _rdoCash.Font = new Font("Segoe UI", 9.5F, FontStyle.Bold);
            _rdoCash.Size = new Size(140, 34);
            _rdoCash.Location = new Point(560, 212);
            _rdoCash.FlatStyle = FlatStyle.Flat;
            _rdoCash.Cursor = Cursors.Hand;
            _rdoCash.Checked = true;

            _rdoTransfer.Appearance = Appearance.Button;
            _rdoTransfer.Text = "Chuyển khoản";
            _rdoTransfer.TextAlign = ContentAlignment.MiddleCenter;
            _rdoTransfer.Font = new Font("Segoe UI", 9.5F, FontStyle.Bold);
            _rdoTransfer.Size = new Size(155, 34);
            _rdoTransfer.Location = new Point(706, 212);
            _rdoTransfer.FlatStyle = FlatStyle.Flat;
            _rdoTransfer.Cursor = Cursors.Hand;

            void UpdateButtonStyle()
            {
                if (_rdoCash.Checked)
                {
                    _paymentMethod = "Tiền mặt";
                    _rdoCash.BackColor = Color.FromArgb(40, 167, 69);
                    _rdoCash.ForeColor = Color.White;
                    _rdoTransfer.BackColor = Color.FromArgb(229, 231, 235);
                    _rdoTransfer.ForeColor = Color.FromArgb(55, 65, 81);
                }
                else
                {
                    _paymentMethod = "Chuyển khoản";
                    _rdoTransfer.BackColor = Color.FromArgb(0, 102, 204);
                    _rdoTransfer.ForeColor = Color.White;
                    _rdoCash.BackColor = Color.FromArgb(229, 231, 235);
                    _rdoCash.ForeColor = Color.FromArgb(55, 65, 81);
                }
            }

            _rdoCash.CheckedChanged += (_,_) => UpdateButtonStyle();
            _rdoTransfer.CheckedChanged += (_,_) => UpdateButtonStyle();
            UpdateButtonStyle();

            this.Controls.Add(_rdoCash);
            this.Controls.Add(_rdoTransfer);
            _rdoCash.BringToFront();
            _rdoTransfer.BringToFront();
        } 
        private bool ShowTransferQrDialog(decimal amount, string ticketCode) 
        { 
            using var qrForm = new Form 
            { 
                Text = "Thanh toán chuyển khoản",
                Size = new Size(360, 470),
                StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false, 
                MinimizeBox = false, 
                BackColor = Color.White 
            };
            
            var lblTitle = new Label
            { 
                Text = "QUÉT MÃ QR ĐỂ THANH TOÁN", 
                Font = new Font("Segoe UI", 11F, FontStyle.Bold), 
                ForeColor = Color.FromArgb(0, 102, 204),
                TextAlign = ContentAlignment.MiddleCenter, 
                Dock = DockStyle.Top, 
                Height = 42 
            };
            
            var picQr = new PictureBox 
            { 
                Size = new Size(210, 210), 
                Location = new Point(67, 48), 
                SizeMode = PictureBoxSizeMode.Zoom, 
                BorderStyle = BorderStyle.FixedSingle, 
                Image = File.Exists("qr_bank.png") 
                    ? Image.FromFile("qr_bank.png") 
                    : CreateSampleQrBitmap() 
            };
            
            var lblAmount = new Label 
            { 
                Text = string.Format(_viCulture, "Số tiền: {0:N0} VNĐ", amount), 
                Font = new Font("Segoe UI", 12F, FontStyle.Bold), 
                ForeColor = Color.Crimson, 
                TextAlign = ContentAlignment.MiddleCenter, 
                Location = new Point(15, 268), 
                Size = new Size(315, 28) 
            };
            
            var lblBankInfo = new Label 
            { 
                Text = $"Ngân hàng: Vietcombank - STK: 9999888868\nChủ TK: BAI DO XE THONG MINH\nNội dung: TT {ticketCode}", 
                Font = new Font("Segoe UI", 9.5F, FontStyle.Regular), 
                ForeColor = Color.FromArgb(55, 65, 81), 
                TextAlign = ContentAlignment.MiddleCenter, 
                Location = new Point(15, 300), 
                Size = new Size(315, 62) 
            };
            
            var btnConfirmPaid = new Button 
            { 
                Text = "Đã nhận chuyển khoản", 
                Font = new Font("Segoe UI", 9.5F, FontStyle.Bold), 
                BackColor = Color.FromArgb(40, 167, 69), 
                ForeColor = Color.White, 
                FlatStyle = FlatStyle.Flat, 
                Size = new Size(185, 38), 
                Location = new Point(22, 375), 
                Cursor = Cursors.Hand, 
                DialogResult = DialogResult.OK 
            };
            
            var btnCancel = new Button 
            { 
                Text = "Hủy", 
                Font = new Font("Segoe UI", 9.5F, FontStyle.Regular), 
                BackColor = Color.FromArgb(229, 231, 235), 
                ForeColor = Color.Black, 
                FlatStyle = FlatStyle.Flat, 
                Size = new Size(105, 38), 
                Location = new Point(215, 375), 
                Cursor = Cursors.Hand, 
                DialogResult = DialogResult.Cancel 
            };
            
            qrForm.Controls.AddRange(new Control[] { lblTitle, picQr, lblAmount, lblBankInfo, btnConfirmPaid, btnCancel }); 
            qrForm.AcceptButton = btnConfirmPaid; 
            qrForm.CancelButton = btnCancel;
            return qrForm.ShowDialog(this) == DialogResult.OK; 
        }
        
        private static Bitmap CreateSampleQrBitmap(int size = 200) 
        { 
            const int modules = 25; 
            int cellSize = size / modules; 
            int actualSize = cellSize * modules; 
            var bmp = new Bitmap(actualSize, actualSize);
            
            using var g = Graphics.FromImage(bmp); 
            g.Clear(Color.White);
            
            bool[,] matrix = new bool[modules, modules];
            
            void DrawFinder(int startRow, int startCol) 
            { 
                for (int r = 0; r < 7; r++)
                {
                    for (int c = 0; c < 7; c++)
                    { 
                        bool isBorder = r == 0 || r == 6 || c == 0 || c == 6;
                        bool isCenter = r >= 2 && r <= 4 && c >= 2 && c <= 4;
                        matrix[startRow + r, startCol + c] = isBorder || isCenter;
                    }
                }
            }
            
            DrawFinder(0, 0); 
            DrawFinder(0, modules - 7); 
            DrawFinder(modules - 7, 0);
            
            var rand = new Random(2026); 
            for (int r = 0; r < modules; r++) 
            { 
                for (int c = 0; c < modules; c++) 
                { 
                    bool inFinder = (r < 8 && c < 8) || (r < 8 && c >= modules - 8) || (r >= modules - 8 && c < 8);
                    if (!inFinder) 
                        matrix[r, c] = rand.Next(2) == 0; 
                } 
            }
            
            for (int r = 0; r < modules; r++) 
            {
                for (int c = 0; c < modules; c++) 
                { 
                    if (matrix[r, c]) 
                        g.FillRectangle(Brushes.Black, c * cellSize, r * cellSize, cellSize, cellSize); 
                } 
            }
            
            return bmp; 
        }
        
        private static string VehicleName(VehicleType? type) =>
            type == VehicleType.Car ? "Ô tô" : type == VehicleType.Motorbike ? "Xe máy" : "";
        
    }
}