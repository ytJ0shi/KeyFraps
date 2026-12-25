using System;
using System.Drawing;
using System.Windows.Forms;

namespace KeyFraps
{
    // Kleiner modaler Dialog: erfasst die naechste Taste ODER Maustaste
    // und liefert deren virtuellen Tastencode + einen Vorschlags-Label.
    public sealed class KeyCaptureForm : Form
    {
        public int CapturedVkCode { get; private set; }
        public string SuggestedLabel { get; private set; } = "";

        private const int VK_LBUTTON = 0x01;
        private const int VK_RBUTTON = 0x02;
        private const int VK_MBUTTON = 0x04;

        public KeyCaptureForm()
        {
            Text = "Taste erfassen";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(300, 100);
            TopMost = true;
            KeyPreview = true;

            var label = new Label
            {
                Text = "Druecke eine Taste oder Maustaste\n(Esc = abbrechen)",
                TextAlign = ContentAlignment.MiddleCenter,
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 10f),
            };
            Controls.Add(label);

            KeyDown += OnKeyDown;
            MouseDown += OnMouseDown;
            // Das Label deckt per Dock=Fill die ganze Flaeche ab, Klicks landen
            // sonst nie beim Form-eigenen MouseDown-Handler.
            label.MouseDown += OnMouseDown;
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                DialogResult = DialogResult.Cancel;
                Close();
                return;
            }

            CapturedVkCode = (int)e.KeyCode;
            SuggestedLabel = e.KeyCode.ToString().ToUpperInvariant();
            DialogResult = DialogResult.OK;
            Close();
        }

        private void OnMouseDown(object sender, MouseEventArgs e)
        {
            switch (e.Button)
            {
                case MouseButtons.Left:
                    CapturedVkCode = VK_LBUTTON;
                    SuggestedLabel = "LMB";
                    break;
                case MouseButtons.Right:
                    CapturedVkCode = VK_RBUTTON;
                    SuggestedLabel = "RMB";
                    break;
                case MouseButtons.Middle:
                    CapturedVkCode = VK_MBUTTON;
                    SuggestedLabel = "MMB";
                    break;
                default:
                    return;
            }
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
