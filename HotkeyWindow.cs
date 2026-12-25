using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace KeyFraps
{
    // Globaler Hotkey ueber RegisterHotKey (kein Hook, kein Code in fremden Prozessen).
    public sealed class HotkeyWindow : NativeWindow, IDisposable
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);
        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        private const int WM_HOTKEY = 0x0312;
        private const uint MOD_NOREPEAT = 0x4000;
        private const int Id = 0x4B46;

        public event Action Pressed;
        public bool Registered { get; private set; }

        public HotkeyWindow()
        {
            CreateHandle(new CreateParams { Parent = new IntPtr(-3) }); // HWND_MESSAGE: unsichtbares Nachrichtenfenster
        }

        // modifiers: 1 = Alt, 2 = Strg, 4 = Umschalt. vk == 0 -> Hotkey aus.
        public bool Set(uint modifiers, int vk)
        {
            if (Registered)
            {
                UnregisterHotKey(Handle, Id);
                Registered = false;
            }
            if (vk != 0)
            {
                Registered = RegisterHotKey(Handle, Id, modifiers | MOD_NOREPEAT, (uint)vk);
            }
            return Registered || vk == 0;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == Id)
            {
                Pressed?.Invoke();
            }
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (Registered)
            {
                UnregisterHotKey(Handle, Id);
                Registered = false;
            }
            DestroyHandle();
        }
    }
}
