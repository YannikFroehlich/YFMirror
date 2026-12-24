using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace YFMirror
{
    internal enum DisplayMode
    {
        Letterbox,
        Cover,
        Stretched,
        VirtualDisplay
    }

    internal enum VideoCodec
    {
        H264,
        H265,
        Av1
    }

    internal enum AudioMode
    {
        Output,
        Duplicate,
        Mic,
        Off
    }

    internal sealed class MirrorProfile
    {
        // Never cuts anything off: "Cover" shows only a quarter of a portrait phone on a 16:9 full screen.
        public DisplayMode Mode = DisplayMode.Letterbox;
        public bool StartFullscreen = false;

        // Qualitaet & Video (0 = scrcpy-Standard)
        public int MaxSize = 0;
        public int MaxFps = 0;
        public int BitrateMbps = 0;
        public VideoCodec Codec = VideoCodec.H264;

        // Audio & Komfort
        public AudioMode Audio = AudioMode.Output;
        public bool TurnScreenOff = false;
        public bool StayAwake = false;
        public bool AlwaysOnTop = false;
        public bool Borderless = false;
        public bool UhidKeyboard = false;
        public bool UhidMouse = false;
        public bool UhidGamepad = false;
        public bool PowerOffOnClose = false;
        public bool ClipboardSync = true;

        public MirrorProfile Clone()
        {
            return (MirrorProfile)MemberwiseClone();
        }

        public void ApplyPreset(string preset)
        {
            if (preset == "gaming")
            {
                MaxSize = 0;
                MaxFps = 120;
                BitrateMbps = 16;
                Codec = VideoCodec.H265;
                Audio = AudioMode.Output;
                StayAwake = true;
                UhidKeyboard = true;
                UhidGamepad = true;
            }
            else if (preset == "wifi")
            {
                MaxSize = 1280;
                MaxFps = 60;
                BitrateMbps = 4;
                Codec = VideoCodec.H265;
                Audio = AudioMode.Output;
            }
            else
            {
                Mode = DisplayMode.Letterbox;
                StartFullscreen = false;
                MaxSize = 0;
                MaxFps = 0;
                BitrateMbps = 0;
                Codec = VideoCodec.H264;
                Audio = AudioMode.Output;
                TurnScreenOff = false;
                StayAwake = false;
                AlwaysOnTop = false;
                Borderless = false;
                UhidKeyboard = false;
                UhidMouse = false;
                UhidGamepad = false;
                PowerOffOnClose = false;
                ClipboardSync = true;
            }
        }

        public void ParseKeyValue(string key, string val)
        {
            if (key == "display_mode")
            {
                if (val == "letterbox") Mode = DisplayMode.Letterbox;
                else if (val == "cover") Mode = DisplayMode.Cover;
                else if (val == "stretched") Mode = DisplayMode.Stretched;
                else if (val == "virtual") Mode = DisplayMode.VirtualDisplay;
            }
            else if (key == "fullscreen") StartFullscreen = ParseBool(val);
            else if (key == "max_size") { int v; if (int.TryParse(val, out v) && v >= 0) MaxSize = v; }
            else if (key == "max_fps") { int v; if (int.TryParse(val, out v) && v >= 0) MaxFps = v; }
            else if (key == "bitrate_mbps") { int v; if (int.TryParse(val, out v) && v >= 0) BitrateMbps = v; }
            else if (key == "video_codec")
            {
                if (val == "h265") Codec = VideoCodec.H265;
                else if (val == "av1") Codec = VideoCodec.Av1;
                else Codec = VideoCodec.H264;
            }
            else if (key == "audio_mode")
            {
                if (val == "duplicate") Audio = AudioMode.Duplicate;
                else if (val == "mic") Audio = AudioMode.Mic;
                else if (val == "off") Audio = AudioMode.Off;
                else Audio = AudioMode.Output;
            }
            else if (key == "turn_screen_off") TurnScreenOff = ParseBool(val);
            else if (key == "stay_awake") StayAwake = ParseBool(val);
            else if (key == "always_on_top") AlwaysOnTop = ParseBool(val);
            else if (key == "borderless") Borderless = ParseBool(val);
            else if (key == "uhid_keyboard") UhidKeyboard = ParseBool(val);
            else if (key == "uhid_mouse") UhidMouse = ParseBool(val);
            else if (key == "uhid_gamepad") UhidGamepad = ParseBool(val);
            else if (key == "power_off_on_close") PowerOffOnClose = ParseBool(val);
            else if (key == "clipboard_sync") ClipboardSync = ParseBool(val);
        }

        public void WriteTo(StringBuilder sb)
        {
            string modeVal = Mode == DisplayMode.Letterbox ? "letterbox"
                : Mode == DisplayMode.Stretched ? "stretched"
                : Mode == DisplayMode.VirtualDisplay ? "virtual"
                : "cover";
            string codecVal = Codec == VideoCodec.H265 ? "h265"
                : Codec == VideoCodec.Av1 ? "av1"
                : "h264";
            string audioVal = Audio == AudioMode.Duplicate ? "duplicate"
                : Audio == AudioMode.Mic ? "mic"
                : Audio == AudioMode.Off ? "off"
                : "output";

            sb.AppendLine("display_mode=" + modeVal);
            sb.AppendLine("fullscreen=" + FormatBool(StartFullscreen));
            sb.AppendLine("max_size=" + MaxSize);
            sb.AppendLine("max_fps=" + MaxFps);
            sb.AppendLine("bitrate_mbps=" + BitrateMbps);
            sb.AppendLine("video_codec=" + codecVal);
            sb.AppendLine("audio_mode=" + audioVal);
            sb.AppendLine("turn_screen_off=" + FormatBool(TurnScreenOff));
            sb.AppendLine("stay_awake=" + FormatBool(StayAwake));
            sb.AppendLine("always_on_top=" + FormatBool(AlwaysOnTop));
            sb.AppendLine("borderless=" + FormatBool(Borderless));
            sb.AppendLine("uhid_keyboard=" + FormatBool(UhidKeyboard));
            sb.AppendLine("uhid_mouse=" + FormatBool(UhidMouse));
            sb.AppendLine("uhid_gamepad=" + FormatBool(UhidGamepad));
            sb.AppendLine("power_off_on_close=" + FormatBool(PowerOffOnClose));
            sb.AppendLine("clipboard_sync=" + FormatBool(ClipboardSync));
        }

        public static bool ParseBool(string val)
        {
            return val == "true" || val == "1";
        }

        public static string FormatBool(bool val)
        {
            return val ? "true" : "false";
        }

        public string ModeDisplayName()
        {
            if (Mode == DisplayMode.Letterbox) return "Einpassen";
            if (Mode == DisplayMode.Cover) return "Ausfüllen (Zoom)";
            if (Mode == DisplayMode.Stretched) return "Strecken";
            return "Virtuelles Display";
        }

        public string ModeDescription()
        {
            if (Mode == DisplayMode.Letterbox)
                return "Zeigt das komplette Handy-Bild unverzerrt. Je nach Seitenverhältnis entstehen schwarze Balken. Im Fenster jederzeit mit Strg+Mausrad oder Alt++ zoombar.";
            if (Mode == DisplayMode.Cover)
                return "Skaliert proportional hoch, bis das Fenster bzw. Vollbild komplett ohne schwarze Balken ausgefüllt ist (überstehende Kanten werden abgeschnitten, nichts wird verzerrt). Den Ausschnitt verschiebst du mit Alt + gedrückter linker Maustaste.";
            if (Mode == DisplayMode.Stretched)
                return "Füllt das Fenster immer zu 100 % ohne Balken und ohne Abschneiden, streckt dabei aber das Seitenverhältnis.";
            return "Erstellt auf Android ein eigenes virtuelles Display genau in deiner PC-Fenster- oder Vollbildauflösung – komplett ohne Balken, ohne Verzerrung und ohne Abschneiden.";
        }

        public string AudioDescription()
        {
            if (Audio == AudioMode.Output)
                return "Leitet den gesamten Android-Ton an den PC weiter (Gerät bleibt dabei stumm; Android 11+).";
            if (Audio == AudioMode.Duplicate)
                return "Spielt Medien-Audio gleichzeitig am PC und auf dem Android-Gerät ab (Android 13+, Apps können Opt-Out setzen).";
            if (Audio == AudioMode.Mic)
                return "Überträgt das Mikrofon des Android-Geräts statt der Medienausgabe.";
            return "Kein Audio übertragen – spart Bandbreite und Akkuleistung.";
        }

        public string SummaryText()
        {
            List<string> parts = new List<string>();
            parts.Add(ModeDisplayName());
            parts.Add(StartFullscreen ? "Vollbild" : "Fenster");
            if (MaxSize > 0) parts.Add(MaxSize + "p");
            if (MaxFps > 0) parts.Add(MaxFps + " FPS");
            if (BitrateMbps > 0) parts.Add(BitrateMbps + " Mbit/s");
            if (Codec == VideoCodec.H265) parts.Add("H.265");
            else if (Codec == VideoCodec.Av1) parts.Add("AV1");
            if (Audio == AudioMode.Off) parts.Add("Ton aus");
            else if (Audio == AudioMode.Duplicate) parts.Add("Ton doppelt");
            else if (Audio == AudioMode.Mic) parts.Add("Mikrofon");
            if (TurnScreenOff) parts.Add("Display aus");
            return string.Join(" · ", parts.ToArray());
        }

        public string BuildScrcpyArgs(AdbDevice device)
        {
            StringBuilder sb = StartArgs(device, "YFMirror - " + device.DisplayName);
            AppendWindowArgs(sb);
            if (Mode == DisplayMode.VirtualDisplay) sb.Append(VirtualDisplayArgs);
            else AppendRenderFitArgs(sb);
            if (MaxSize > 0) sb.Append(" --max-size=").Append(MaxSize);
            if (MaxFps > 0) sb.Append(" --max-fps=").Append(MaxFps);
            AppendEncoderArgs(sb);
            AppendAudioArgs(sb);
            if (TurnScreenOff) sb.Append(" --turn-screen-off");
            AppendControlArgs(sb);
            return sb.ToString();
        }

        public string BuildAppLaunchArgs(AdbDevice device, string packageName, string appName, bool forceStop)
        {
            StringBuilder sb = StartArgs(device, "YFMirror - " + (string.IsNullOrEmpty(appName) ? packageName : appName));
            sb.Append(VirtualDisplayArgs);
            sb.Append(" --start-app=\"").Append(forceStop ? "+" : "").Append(packageName.Replace("\"", "").Trim()).Append("\"");
            AppendWindowArgs(sb);
            if (MaxFps > 0) sb.Append(" --max-fps=").Append(MaxFps);
            AppendEncoderArgs(sb);
            AppendAudioArgs(sb);
            AppendControlArgs(sb);
            return sb.ToString();
        }

        public string BuildCameraArgs(AdbDevice device, string facing, int cameraFps, bool includeMic)
        {
            StringBuilder sb = StartArgs(device, "YFMirror Kamera - " + device.DisplayName);
            sb.Append(" --video-source=camera --camera-facing=").Append(facing == "front" || facing == "external" ? facing : "back");
            if (cameraFps > 0) sb.Append(" --camera-fps=").Append(cameraFps);
            AppendWindowArgs(sb);
            AppendRenderFitArgs(sb);
            AppendEncoderArgs(sb);
            sb.Append(includeMic ? " --audio-source=mic" : " --no-audio");
            return sb.ToString();
        }

        // Added to any of the argument lists above.
        public static string RecordArgs(string path)
        {
            return " --record=\"" + path + "\"";
        }

        private const string VirtualDisplayArgs = " --new-display --flex-display --keep-active";

        private static StringBuilder StartArgs(AdbDevice device, string title)
        {
            return new StringBuilder("-s \"").Append(device.Serial).Append("\" --window-title=\"").Append(title.Replace("\"", "").TrimEnd('\\')).Append("\"");
        }

        private void AppendWindowArgs(StringBuilder sb)
        {
            if (StartFullscreen) sb.Append(" --fullscreen");
            if (AlwaysOnTop) sb.Append(" --always-on-top");
            if (Borderless) sb.Append(" --window-borderless");
        }

        // The camera has no virtual display and fills the window instead.
        private void AppendRenderFitArgs(StringBuilder sb)
        {
            if (Mode == DisplayMode.Letterbox) sb.Append(" --render-fit=letterbox");
            else if (Mode == DisplayMode.Stretched) sb.Append(" --render-fit=stretched --no-window-aspect-ratio-lock");
            else sb.Append(" --render-fit=cover --no-window-aspect-ratio-lock");
        }

        private void AppendEncoderArgs(StringBuilder sb)
        {
            if (BitrateMbps > 0) sb.Append(" --video-bit-rate=").Append(BitrateMbps).Append("M");
            if (Codec == VideoCodec.H265) sb.Append(" --video-codec=h265");
            else if (Codec == VideoCodec.Av1) sb.Append(" --video-codec=av1");
        }

        private void AppendAudioArgs(StringBuilder sb)
        {
            if (Audio == AudioMode.Off) sb.Append(" --no-audio");
            else if (Audio == AudioMode.Duplicate) sb.Append(" --audio-source=playback --audio-dup");
            else if (Audio == AudioMode.Mic) sb.Append(" --audio-source=mic");
        }

        private void AppendControlArgs(StringBuilder sb)
        {
            if (StayAwake) sb.Append(" --stay-awake");
            if (PowerOffOnClose) sb.Append(" --power-off-on-close");
            if (UhidKeyboard) sb.Append(" --keyboard=uhid");
            if (UhidMouse) sb.Append(" --mouse=uhid");
            if (UhidGamepad) sb.Append(" --gamepad=uhid");
            if (!ClipboardSync) sb.Append(" --no-clipboard-autosync");
        }
    }
}
