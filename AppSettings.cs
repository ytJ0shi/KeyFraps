using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace KeyFraps
{
    // Alle einstellbaren Werte, persistiert unter %AppData%\KeyFraps\settings.json.
    public sealed class AppSettings
    {
        private const int VK_LBUTTON = 0x01;
        private const int VK_RBUTTON = 0x02;
        private const int VK_SPACE = 0x20;
        private const int VK_W = 0x57;
        private const int VK_A = 0x41;
        private const int VK_S = 0x53;
        private const int VK_D = 0x44;

        // --- Basis-Layout-Konstanten (muessen zu OverlayForm passen) ---
        private const int S = 42, Gap = 7, Wx = 52, Wy = 8, SpaceHeight = 32, MouseBtnWidth = 70;

        public float Scale { get; set; } = 1.0f;
        public bool HoverFadeEnabled { get; set; } = false;   // Overlay um den Mauszeiger herum durchsichtig
        public float HoverFadeOpacity { get; set; } = 15f;    // 0-100 %, Restdeckkraft in der Zeigermitte
        public float HoverFadeRadius { get; set; } = 120f;    // 30-400 px, Radius des ausgeblendeten Kreises
        public int PollIntervalMs { get; set; } = 4; // ~250 Hz Standard

        // Eingabegeraete (profilgebunden). InputMode = Start-/Standardmodus; Umschaltung Standard: manuell.
        public InputMode InputMode { get; set; } = InputMode.KeyboardMouse;
        public bool AutoSwitchModes { get; set; } = false;
        public bool AutoKeyboardMouse { get; set; } = true;
        public bool AutoController { get; set; } = true;
        public bool AutoTablet { get; set; } = true;
        public ControllerTypeSetting ControllerType { get; set; } = ControllerTypeSetting.Auto;
        public float StickTravelScale { get; set; } = 2.2f; // Stick-Ausschlag (Faktor, 1 = Original)

        public float MouseSensitivity { get; set; } = 0.06f;   // Kalibrierung: wie stark eine Bewegung auslenkt
        public float MouseDecayPer16ms { get; set; } = 0.80f;  // Kalibrierung: wie schnell der Punkt zurueckfedert

        // Alt (bis v1.3): Rainbow-Schalter. Wird nur noch gelesen und beim Laden in ColorAnim ueberfuehrt (siehe Normalize).
        public bool RainbowMode { get; set; } = false;
        public double RainbowSpeedDegPerSec { get; set; } = 90.0;

        // Farbanimation, Flaechenfarbe, Glanz und Kontur
        public ColorAnimSettings ColorAnim { get; set; } = new();
        public ColorAnimSettings TextAnim { get; set; } = new();   // Textanimation (Tastenbeschriftung), eigene Einstellungen, standardmaessig aus
        public int PanelArgb { get; set; } = Color.FromArgb(110, 25, 25, 30).ToArgb(); // Flaeche: Mauskreis, Controller-Gehaeuse, Tablet-Rahmen
        public float ShinePercent { get; set; } = 100f;   // Glanz der 3D-Tasten/Geraete-Skins, 0-150 %
        public float OutlineWidth { get; set; } = 1.5f;   // Kontur in px (0 = aus), 1.5 = bisheriges Aussehen

        // Optionale Farben pro Controller-Teil (Schluessel = Teilname, z. B. "cross", "ls_cap"). Wird beim Aendern komplett
        // ersetzt (nie veraendert), weil der Overlay-Thread die Referenz parallel liest.
        public Dictionary<string, PartColorSetting> ControllerColors { get; set; } = new();

        public int IdleArgb { get; set; } = Color.FromArgb(128, 30, 30, 34).ToArgb();
        public int ActiveArgb { get; set; } = Color.FromArgb(128, 60, 200, 90).ToArgb();
        public int BorderArgb { get; set; } = Color.FromArgb(140, 230, 230, 230).ToArgb();
        public int AccentArgb { get; set; } = Color.FromArgb(230, 90, 200, 255).ToArgb();

        public bool GridSnap { get; set; } = true;
        public int GridSize { get; set; } = 10;

        public TextStyleSettings LabelStyle { get; set; } = TextStyleSettings.DefaultLabel();
        public TextStyleSettings CpsStyle { get; set; } = TextStyleSettings.DefaultCps();

        public bool KeyHeatmapMode { get; set; } = false;
        public int KeyHeatColdArgb { get; set; } = Color.FromArgb(90, 70, 130, 230).ToArgb();
        public int KeyHeatHotArgb { get; set; } = Color.FromArgb(210, 235, 70, 60).ToArgb();
        public float KeyHeatGainPerPress { get; set; } = 0.12f;   // 0.01-1.0, Zuwachs pro Tastendruck
        public float KeyHeatCooldownSeconds { get; set; } = 25f;  // Zeit von voll (1.0) auf 0

        public bool MouseHeatmapMode { get; set; } = false;
        public int MouseHeatColdArgb { get; set; } = Color.FromArgb(110, 70, 130, 230).ToArgb();
        public int MouseHeatHotArgb { get; set; } = Color.FromArgb(200, 235, 70, 60).ToArgb();
        public float MouseHeatGainPerSecond { get; set; } = 4f;   // wie schnell eine Zelle bei Dauer-Aufenthalt "voll" wird
        public float MouseHeatCooldownSeconds { get; set; } = 8f; // Zeit von voll auf 0

        [JsonIgnore] public Color KeyHeatCold => Color.FromArgb(KeyHeatColdArgb);
        [JsonIgnore] public Color KeyHeatHot => Color.FromArgb(KeyHeatHotArgb);
        [JsonIgnore] public Color MouseHeatCold => Color.FromArgb(MouseHeatColdArgb);
        [JsonIgnore] public Color MouseHeatHot => Color.FromArgb(MouseHeatHotArgb);

        public bool ShowMouseCircle { get; set; } = true;
        public bool Keys3D { get; set; } = false;       // 3D-Tasten (Skin-Grafiken) statt flacher Formen
        public bool DeviceSkins { get; set; } = true;   // detaillierte PS5-Controller- und Tablet-Grafik
        public bool TouchpadDrawing { get; set; } = true;        // PS5-Touchpad: Fingerbewegungen als verblassende Striche zeigen
        public float TouchpadDrawFadeSeconds { get; set; } = 1.5f; // Ausblendzeit der Striche, 0.3-10 s
        public float LabelFontScale { get; set; } = 1.0f; // Schriftgroesse Tastenname
        public float CpsFontScale { get; set; } = 1.0f;   // Schriftgroesse CPS-Zahl
        public float MouseCircleScale { get; set; } = 1.0f; // Groesse des Mauskreises (unabhaengig von Scale)

        public float MouseCircleX { get; set; } = 165f;
        public float MouseCircleY { get; set; } = 218f;

        public List<KeyBinding> Keys { get; set; } = CreateDefaultKeys();

        [JsonIgnore] public Color Idle => Color.FromArgb(IdleArgb);
        [JsonIgnore] public Color Active => Color.FromArgb(ActiveArgb);
        [JsonIgnore] public Color Border => Color.FromArgb(BorderArgb);
        [JsonIgnore] public Color Accent => Color.FromArgb(AccentArgb);
        [JsonIgnore] public Color Panel => Color.FromArgb(PanelArgb);

        // Events werden von System.Text.Json ohnehin nie serialisiert, kein JsonIgnore noetig/erlaubt.
        public event EventHandler Changed;
        public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

        public static List<KeyBinding> CreateDefaultKeys() => new()
        {
            new KeyBinding { Label = "W", VkCode = VK_W, X = Wx + S + Gap, Y = Wy, Width = S, Height = S },
            new KeyBinding { Label = "A", VkCode = VK_A, X = Wx, Y = Wy + S + Gap, Width = S, Height = S },
            new KeyBinding { Label = "S", VkCode = VK_S, X = Wx + S + Gap, Y = Wy + S + Gap, Width = S, Height = S },
            new KeyBinding { Label = "D", VkCode = VK_D, X = Wx + 2 * (S + Gap), Y = Wy + S + Gap, Width = S, Height = S },
            new KeyBinding { Label = "SPACE", VkCode = VK_SPACE, X = Wx, Y = Wy + 2 * (S + Gap), Width = 3 * S + 2 * Gap, Height = SpaceHeight },
            new KeyBinding { Label = "LMB", VkCode = VK_LBUTTON, X = Wx + 3 * (S + Gap) + 22, Y = Wy, Width = MouseBtnWidth, Height = S },
            new KeyBinding { Label = "RMB", VkCode = VK_RBUTTON, X = Wx + 3 * (S + Gap) + 22, Y = Wy + S + Gap, Width = MouseBtnWidth, Height = S },
        };

        private static string PathOnDisk => Path.Combine(AppInfo.DataDir, "settings.json");

        public void Normalize()
        {
            LabelStyle ??= TextStyleSettings.DefaultLabel();
            CpsStyle ??= TextStyleSettings.DefaultCps();
            ControllerColors ??= new();
            ColorAnim ??= new ColorAnimSettings();
            TextAnim ??= new ColorAnimSettings();
            if (RainbowMode)
            {
                // Altes Rainbow (Aktiv + Akzent rotieren) -> Regenbogen-Welle auf Aktiv + Akzent
                ColorAnim.Mode = ColorAnimMode.RainbowWave;
                ColorAnim.AnimIdle = ColorAnim.AnimBorder = ColorAnim.AnimPanel = false;
                ColorAnim.AnimActive = ColorAnim.AnimAccent = true;
                ColorAnim.Speed = (float)(RainbowSpeedDegPerSec / 90.0);
                RainbowMode = false;
            }
            ColorAnim.Normalize();
            TextAnim.Normalize();
            HoverFadeOpacity = float.IsFinite(HoverFadeOpacity) ? Math.Clamp(HoverFadeOpacity, 0f, 100f) : 15f;
            HoverFadeRadius = float.IsFinite(HoverFadeRadius) ? Math.Clamp(HoverFadeRadius, 30f, 400f) : 120f;
            ShinePercent = Math.Clamp(ShinePercent, 0f, 150f);
            OutlineWidth = Math.Clamp(OutlineWidth, 0f, 3f);
            MouseCircleScale = float.IsFinite(MouseCircleScale) ? Math.Clamp(MouseCircleScale, 0.5f, 2.5f) : 1f;
            TouchpadDrawFadeSeconds = float.IsFinite(TouchpadDrawFadeSeconds) ? Math.Clamp(TouchpadDrawFadeSeconds, 0.3f, 10f) : 1.5f;
            if (Keys == null || Keys.Count == 0)
            {
                Keys = CreateDefaultKeys();
            }
        }

        // Uebernimmt alle (serialisierten) Werte von src, damit das Objekt beim Profilwechsel
        // dasselbe bleibt und alle Referenzen (Overlay, Settings-Fenster) gueltig bleiben.
        public void CopyFrom(AppSettings src)
        {
            var clone = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(src));
            clone.Normalize();
            foreach (PropertyInfo p in typeof(AppSettings).GetProperties())
            {
                if (p.CanWrite && p.GetCustomAttribute<JsonIgnoreAttribute>() == null)
                {
                    p.SetValue(this, p.GetValue(clone));
                }
            }
        }

        // Wird vom ProfileManager gesetzt: Save() schreibt dann ins aktive Profil.
        [JsonIgnore] public Action PersistHandler { get; set; }

        public static AppSettings Load()
        {
            try
            {
                string p = PathOnDisk;
                if (File.Exists(p))
                {
                    string json = File.ReadAllText(p);
                    AppSettings loaded = JsonSerializer.Deserialize<AppSettings>(json);
                    if (loaded != null)
                    {
                        loaded.Normalize();
                        return loaded;
                    }
                }
            }
            catch
            {
                // Beschaedigte/fehlende Datei -> Standardwerte
            }
            return new AppSettings();
        }

        public void Save()
        {
            if (PersistHandler != null)
            {
                PersistHandler();
                return;
            }
            try
            {
                string p = PathOnDisk;
                Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                string json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(p, json);
            }
            catch
            {
                // Speichern ist nicht kritisch, App laeuft auch ohne Persistenz weiter.
            }
        }
    }
}
