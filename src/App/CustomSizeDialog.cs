using System;
using System.Drawing;
using System.Windows.Forms;

namespace AiQuotaPet.App
{
    public sealed class CustomSizeDialog : Form
    {
        private Label _titleLabel;
        private readonly Func<int> _getMaxAllowed;
        private readonly Func<int, int> _getWindowHeightForBase;
        private readonly Action<int?> _setPreview;
        private readonly TrackBar _track;
        private readonly TextBox _input;
        private readonly Button _minusBtn;
        private readonly Button _plusBtn;
        private readonly Label _infoLabel;
        private readonly Label _errorLabel;
        private readonly Button _fitBtn;
        private readonly Button _okBtn;
        private readonly Button _cancelBtn;
        private bool _syncing;

        public int CommittedValue { get; private set; }

        public CustomSizeDialog(int initialValue, Func<int> getMaxAllowed, Func<int, int> getWindowHeightForBase, Action<int?> setPreview)
        {
            _getMaxAllowed = getMaxAllowed;
            _getWindowHeightForBase = getWindowHeightForBase;
            _setPreview = setPreview;
            CommittedValue = initialValue;

            Text = "自定义尺寸";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            TopMost = true;
            Width = 470;
            Height = 285;
            StartPosition = FormStartPosition.CenterScreen;
            KeyPreview = true;

            var title = _titleLabel = new Label
            {
                Text = "调整桌宠基准尺寸（全角色共用）",
                Left = 18, Top = 14, Width = 420, Height = 24,
                Font = new Font("Microsoft YaHei UI", 10, FontStyle.Bold)
            };
            _track = new TrackBar { Left = 18, Top = 44, Width = 300, Height = 45, TickFrequency = 20, Minimum = SizeDialogLogic.MinSize, Maximum = SizeDialogLogic.MaxSize };
            _input = new TextBox { Left = 328, Top = 50, Width = 100, Text = initialValue.ToString() };
            _minusBtn = new Button { Left = 18, Top = 94, Width = 78, Height = 30, Text = "−5%" };
            _plusBtn = new Button { Left = 104, Top = 94, Width = 78, Height = 30, Text = "+5%" };
            _infoLabel = new Label { Left = 192, Top = 121, Width = 260, Height = 22, Text = "" };
            _errorLabel = new Label { Left = 18, Top = 159, Width = 428, Height = 24, ForeColor = Color.Firebrick, Text = "" };
            _fitBtn = new Button { Left = 18, Top = 191, Width = 190, Height = 32, Text = "", Visible = false };
            _okBtn = new Button { Left = 270, Top = 191, Width = 80, Height = 32, Text = "确认", DialogResult = DialogResult.OK };
            _cancelBtn = new Button { Left = 360, Top = 191, Width = 80, Height = 32, Text = "取消", DialogResult = DialogResult.Cancel };

            _track.ValueChanged += delegate { if (!_syncing) SetFromTrack(); };
            _input.TextChanged += delegate { if (!_syncing) ValidateAndPreview(); };
            _minusBtn.Click += delegate { ApplyStep(0.95); };
            _plusBtn.Click += delegate { ApplyStep(1.05); };
            _fitBtn.Click += delegate { ApplyFitValue(); };
            _okBtn.Click += delegate
            {
                var vr = SizeDialogLogic.ValidateInput(_input.Text, SafeMax());
                if (!vr.IsValid)
                {
                    DialogResult = DialogResult.None;
                    ShowValidation(vr);
                    return;
                }
                CommittedValue = vr.Value;
                DialogResult = DialogResult.OK;
                Close();
            };
            _cancelBtn.Click += delegate { CancelAndClose(); };

            Controls.Add(title);
            Controls.Add(_track);
            Controls.Add(_input);
            Controls.Add(_minusBtn);
            Controls.Add(_plusBtn);
            Controls.Add(_infoLabel);
            Controls.Add(_errorLabel);
            Controls.Add(_fitBtn);
            Controls.Add(_okBtn);
            Controls.Add(_cancelBtn);
            AcceptButton = _okBtn;
            CancelButton = _cancelBtn;

            KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) { e.Handled = true; e.SuppressKeyPress = true; CancelAndClose(); } };
            FormClosing += (s, e) => { if (DialogResult != DialogResult.OK) _setPreview(null); };
            _track.HandleCreated += delegate { LayoutRows(); };

            SyncControls(initialValue);
            UpdateInfo(initialValue);
            LayoutRows();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            LayoutRows();
        }

        private void LayoutRows()
        {
            int fullW = Math.Max(200, ClientSize.Width - 36);
            int titleH = MeasureLabelHeight(_titleLabel, "调整桌宠基准尺寸（全角色共用）", fullW);
            _titleLabel.Top = 14; _titleLabel.Width = fullW; _titleLabel.Height = Math.Max(26, titleH);
            int trackTop = _titleLabel.Bottom + 6;
            _track.Top = trackTop;
            _input.Top = trackTop + 6;

            int row2Top = _track.Bottom + 8;
            _minusBtn.Left = 18;
            _minusBtn.Top = row2Top;
            _plusBtn.Left = 104;
            _plusBtn.Top = row2Top;

            int infoTop = row2Top + 38;
            int infoH = Math.Max(24, MeasureLabelHeight(_infoLabel, "基准 1400 px · 当前约高 1400 px", fullW));
            _infoLabel.Left = 18;
            _infoLabel.Top = infoTop;
            _infoLabel.Width = fullW;
            _infoLabel.Height = infoH;
            _infoLabel.TextAlign = ContentAlignment.MiddleLeft;

            int errorTop = infoTop + infoH + 4;
            int sampleErrH = MeasureLabelHeight(_errorLabel, "当前屏幕与停靠规则最多完整显示约 1400 px，可一键改为该值", fullW);
            int curErrH = string.IsNullOrEmpty(_errorLabel.Text) ? 0 : MeasureLabelHeight(_errorLabel, _errorLabel.Text, fullW);
            int errorH = Math.Max(24, Math.Max(sampleErrH, curErrH));
            _errorLabel.Left = 18;
            _errorLabel.Top = errorTop;
            _errorLabel.Width = fullW;
            _errorLabel.Height = errorH;

            int btnRowTop = errorTop + errorH + 10;
            _fitBtn.Left = 18;
            _fitBtn.Top = btnRowTop;
            _fitBtn.Width = 190;
            _fitBtn.Height = 32;
            _okBtn.Left = 270;
            _okBtn.Top = btnRowTop;
            _cancelBtn.Left = 360;
            _cancelBtn.Top = btnRowTop;

            int clientHeight = btnRowTop + 32 + 16;
            if (ClientSize.Width > 0 && ClientSize.Height != clientHeight)
                ClientSize = new Size(ClientSize.Width, clientHeight);
        }

        private static int MeasureLabelHeight(Label lbl, string text, int width)
        {
            Size sz = TextRenderer.MeasureText(text ?? "", lbl.Font, new Size(width, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
            return sz.Height + 4;
        }

        private int SafeMax()
        {
            try
            {
                int m = _getMaxAllowed();
                if (m < SizeDialogLogic.MinSize) m = SizeDialogLogic.MinSize;
                if (m > SizeDialogLogic.MaxSize) m = SizeDialogLogic.MaxSize;
                return m;
            }
            catch { return SizeDialogLogic.MaxSize; }
        }

        private void SetFromTrack()
        {
            _syncing = true;
            _input.Text = _track.Value.ToString();
            _syncing = false;
            ValidateAndPreview();
        }

        private void ApplyStep(double factor)
        {
            int current = initialFromTextOrDefault();
            ApplyValue(SizeDialogLogic.RoundPercent(current, factor));
        }

        private int initialFromTextOrDefault()
        {
            int v;
            return int.TryParse(_input.Text, out v) ? v : CommittedValue;
        }

        private void ApplyValue(int val)
        {
            int max = SafeMax();
            if (val > max) val = max;
            if (val < SizeDialogLogic.MinSize) val = SizeDialogLogic.MinSize;
            _syncing = true;
            _input.Text = val.ToString();
            _track.Value = Math.Max(_track.Minimum, Math.Min(_track.Maximum, val));
            _syncing = false;
            ValidateAndPreview();
        }

        private void ApplyFitValue()
        {
            ApplyValue(SafeMax());
        }

        private void SyncControls(int val)
        {
            _syncing = true;
            int max = SafeMax();
            _track.Minimum = SizeDialogLogic.MinSize;
            _track.Maximum = Math.Max(SizeDialogLogic.MinSize, max);
            _track.Value = Math.Max(_track.Minimum, Math.Min(_track.Maximum, val));
            _input.Text = val.ToString();
            _syncing = false;
        }

        private void ShowValidation(SizeValidationResult vr)
        {
            _errorLabel.Text = vr.Reason;
            _fitBtn.Visible = !vr.IsValid;
            _fitBtn.Text = vr.IsValid ? "" : ("设为可用上限 " + vr.MaxAllowed + " px");
            _okBtn.Enabled = vr.IsValid;
            UpdateInfo(vr.IsValid ? vr.Value : (_input.Text.Length > 0 ? -1 : 0));
        }

        private void ValidateAndPreview()
        {
            int max = SafeMax();
            _track.Maximum = Math.Max(SizeDialogLogic.MinSize, max);
            var vr = SizeDialogLogic.ValidateInput(_input.Text, max);
            ShowValidation(vr);
            if (vr.IsValid)
            {
                _syncing = true;
                _track.Value = Math.Max(_track.Minimum, Math.Min(_track.Maximum, vr.Value));
                _syncing = false;
                _setPreview(vr.Value);
            }
        }

        private void UpdateInfo(int previewBase)
        {
            int baseToShow = previewBase > 0 ? previewBase : CommittedValue;
            int wh;
            try { wh = _getWindowHeightForBase(baseToShow); } catch { wh = baseToShow; }
            _infoLabel.Text = "基准 " + baseToShow + " px · 当前约高 " + wh + " px";
            if (_minusBtn != null && _track != null) LayoutRows();
        }

        public void CancelAndClose()
        {
            DialogResult = DialogResult.Cancel;
            _setPreview(null);
            Close();
        }

        // Test-friendly accessors (no dialog loop needed to verify wiring).
        public void TestSetInputText(string text) { _input.Text = text; ValidateAndPreview(); }
        public void TestStepPlus() { ApplyStep(1.05); }
        public void TestStepMinus() { ApplyStep(0.95); }
        public void TestApplyFit() { ApplyFitValue(); }
        public void TestConfirmClick() { _okBtn.PerformClick(); }
        public void TestEscape() { CancelAndClose(); }
        public string InfoText { get { return _infoLabel.Text; } }
        public string ErrorText { get { return _errorLabel.Text; } }
        public bool FitButtonVisible { get { return _fitBtn.Visible; } }
        public bool OkEnabled { get { return _okBtn.Enabled; } }
    }
}
