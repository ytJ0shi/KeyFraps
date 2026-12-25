using System;

namespace KeyFraps
{
    public enum InputMode
    {
        KeyboardMouse = 0,
        Controller = 1,
        Tablet = 2,
    }

    // Einstellung: Controller-Typ automatisch erkennen oder manuell vorgeben.
    public enum ControllerTypeSetting
    {
        Auto = 0,
        Xbox = 1,
        PlayStation = 2,
    }

    public enum ControllerKind
    {
        Xbox,
        PlayStation,
    }

    // Normalisierter Controller-Zustand (Positionsnamen statt Herstellerlabels):
    // South = A / Kreuz, East = B / Kreis, West = X / Quadrat, North = Y / Dreieck.
    // Sticks: -1..1, +X rechts, +Y unten (Bildschirmrichtung). Trigger: 0..1.
    // Ein Finger auf dem PlayStation-Touchpad. X/Y normalisiert 0..1 (links/oben = 0).
    public sealed class TouchPoint
    {
        public bool Active;
        public float X, Y;
        public int Id;
    }

    public sealed class ControllerState
    {
        // Touchpad-Finger (DualSense/DS4 melden bis zu 2 Finger).
        public readonly TouchPoint[] Touch = { new TouchPoint(), new TouchPoint() };
        public bool TouchActive => Touch[0].Active || Touch[1].Active;

        public bool Connected;
        public ControllerKind Kind;
        public string Source = "";
        public DateTime LastReport = DateTime.MinValue;

        public bool South, East, West, North;
        public bool L1, R1, L3, R3;
        public bool Up, Down, Left, Right;
        public bool Start, Select, Home, Touchpad;
        public float LT, RT;
        public float LX, LY, RX, RY;

        public const float StickDeadzone = 0.15f;
        public const float TriggerThreshold = 0.15f;

        // True, wenn gerade ein Knopf gedrueckt ist oder ein Stick/Trigger ausgelenkt wird.
        public bool IsActive =>
            Connected && (South || East || West || North || L1 || R1 || L3 || R3 || Up || Down || Left || Right
                || Start || Select || Home || Touchpad || TouchActive
                || LT > TriggerThreshold || RT > TriggerThreshold
                || Math.Abs(LX) > StickDeadzone || Math.Abs(LY) > StickDeadzone
                || Math.Abs(RX) > StickDeadzone || Math.Abs(RY) > StickDeadzone);

        public void ClearInputs()
        {
            South = East = West = North = false;
            L1 = R1 = L3 = R3 = false;
            Up = Down = Left = Right = false;
            Start = Select = Home = Touchpad = false;
            LT = RT = 0f;
            LX = LY = RX = RY = 0f;
            foreach (TouchPoint t in Touch) { t.Active = false; t.X = t.Y = 0f; t.Id = 0; }
        }
    }

    // Stiftzustand: X/Y relativ zur Tablet-Flaeche (0..1), nicht zum Bildschirm.
    public sealed class TabletState
    {
        public bool Present;           // Tablet hat mindestens ein Paket gesendet
        public bool InRange;           // Stift in Reichweite
        public bool Touching;          // Stiftspitze aufgesetzt
        public bool Barrel, Barrel2, Eraser;
        public float X = 0.5f, Y = 0.5f;
        public float Pressure;         // 0..1
        public float TiltX, TiltY;     // -1..1 (falls vorhanden)
        public float Aspect = 16f / 10f;
        public DateTime LastPacket = DateTime.MinValue;
        public string Device = "";
    }
}
