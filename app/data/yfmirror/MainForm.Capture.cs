using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace YFMirror
{
    // Recordings, screenshots and the log page
    internal sealed partial class MainForm
    {
        // Devices page
        private Label captureStatusLabel;
        private PillButton openCaptureButton;
        private string lastCapturePath;
        private bool takingScreenshot;

        // Settings page
        private Label recordFolderLabel;
        private Label screenshotFolderLabel;
        private ChoicePill recordMkvButton;
        private ChoicePill recordMp4Button;
        private ToggleSwitch screenshotClipboardSwitch;

        // Log page
        private readonly SessionLog sessionLog = new SessionLog();
        private TextBox logBox;
        private int shownLogVersion = -1;

        private void ShowCaptureStatus(string text, Color color, string path)
        {
            lastCapturePath = path;
            captureStatusLabel.Text = text;
            captureStatusLabel.ForeColor = color;
            captureStatusLabel.Visible = true;
            openCaptureButton.Visible = path != null;
        }

        private void OpenCaptureFolder()
        {
            if (lastCapturePath == null) return;
            try
            {
                Process.Start("explorer.exe", "/select,\"" + lastCapturePath + "\"");
            }
            catch (Win32Exception ex)
            {
                ShowCaptureStatus("Ordner konnte nicht geöffnet werden: " + ex.Message, Theme.Danger, lastCapturePath);
            }
        }

        private void TakeScreenshotAsync(AdbDevice device)
        {
            if (takingScreenshot || !device.IsReady) return;
            takingScreenshot = true;
            ShowCaptureStatus("Screenshot von " + device.DisplayName + "...", Theme.Muted, null);
            string folder = settings.EffectiveScreenshotFolder;

            ThreadPool.QueueUserWorkItem(delegate
            {
                string path = null;
                byte[] png = null;
                string error = null;
                try
                {
                    png = Captures.Screenshot(ToolPath("adb"), device.Serial, AppDir);
                    path = Captures.NewFile(folder, device.DisplayName, ".png", DateTime.Now);
                    File.WriteAllBytes(path, png);
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                }

                SafeUiInvoke(delegate
                {
                    takingScreenshot = false;
                    if (error != null)
                    {
                        ShowCaptureStatus("Screenshot fehlgeschlagen: " + error, Theme.Danger, null);
                        return;
                    }
                    string text = "Screenshot gespeichert: " + path;
                    if (settings.ScreenshotToClipboard) text += CopyImage(png) ? " (auch in der Zwischenablage)" : " (Zwischenablage ist gerade belegt)";
                    ShowCaptureStatus(text, Theme.Success, path);
                });
            });
        }

        private static bool CopyImage(byte[] png)
        {
            try
            {
                using (MemoryStream stream = new MemoryStream(png))
                using (Image image = Image.FromStream(stream))
                {
                    Clipboard.SetImage(image);
                }
                return true;
            }
            catch (ExternalException)
            {
                return false;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        private void ShowRecordingResult(MirrorSession session)
        {
            if (session.RecordPath == null) return;
            FileInfo file = new FileInfo(session.RecordPath);
            if (file.Exists && file.Length > 0) ShowCaptureStatus("Aufnahme gespeichert: " + file.FullName, Theme.Success, file.FullName);
            else ShowCaptureStatus("Es wurde nichts aufgenommen.", Theme.Warning, null);
        }

        private Card BuildCaptureSettingsCard()
        {
            recordFolderLabel = Theme.Hint("", 660);
            screenshotFolderLabel = Theme.Hint("", 660);
            recordMkvButton = new ChoicePill("MKV (empfohlen)", delegate { SetRecordFormat(false); });
            recordMp4Button = new ChoicePill("MP4", delegate { SetRecordFormat(true); });
            screenshotClipboardSwitch = new ToggleSwitch(
                "Screenshots auch in die Zwischenablage kopieren",
                "Das Bild lässt sich danach direkt mit Strg+V einfügen.");
            screenshotClipboardSwitch.CheckedChanged += delegate
            {
                if (updatingSettingsUi) return;
                settings.ScreenshotToClipboard = screenshotClipboardSwitch.Checked;
                settings.Save();
            };

            return new Card(
                "Aufnahme & Screenshots",
                Theme.FieldLabel("Format der Aufnahme"),
                Theme.Row(recordMkvButton, recordMp4Button),
                Theme.Hint("Eine MKV-Datei bleibt auch nach einem Absturz lesbar. Eine MP4-Datei ist erst nach dem regulären Beenden der Spiegelung fertig.", 660),
                Theme.FieldLabel("Ordner für Aufnahmen"),
                recordFolderLabel,
                Theme.Row(new PillButton("Ordner wählen...", ButtonKind.Secondary, delegate
                {
                    string chosen = ChooseFolder(settings.EffectiveRecordFolder);
                    if (chosen == null) return;
                    settings.RecordFolder = chosen;
                    settings.Save();
                    RefreshSettingsUi();
                }, true)),
                Theme.FieldLabel("Ordner für Screenshots"),
                screenshotFolderLabel,
                Theme.Row(new PillButton("Ordner wählen...", ButtonKind.Secondary, delegate
                {
                    string chosen = ChooseFolder(settings.EffectiveScreenshotFolder);
                    if (chosen == null) return;
                    settings.ScreenshotFolder = chosen;
                    settings.Save();
                    RefreshSettingsUi();
                }, true)),
                screenshotClipboardSwitch);
        }

        private void SetRecordFormat(bool mp4)
        {
            settings.RecordMp4 = mp4;
            settings.Save();
            RefreshSettingsUi();
        }

        private void RefreshCaptureSettingsUi()
        {
            recordMkvButton.Selected = !settings.RecordMp4;
            recordMp4Button.Selected = settings.RecordMp4;
            recordFolderLabel.Text = settings.EffectiveRecordFolder;
            screenshotFolderLabel.Text = settings.EffectiveScreenshotFolder;
            screenshotClipboardSwitch.Checked = settings.ScreenshotToClipboard;
        }

        private string ChooseFolder(string current)
        {
            using (FolderBrowserDialog dialog = new FolderBrowserDialog { SelectedPath = current })
            {
                return dialog.ShowDialog(this) == DialogResult.OK ? dialog.SelectedPath : null;
            }
        }

        private Panel BuildLogPage()
        {
            logBox = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                WordWrap = false,
                ScrollBars = ScrollBars.Both,
                BorderStyle = BorderStyle.None,
                BackColor = Theme.Inset,
                ForeColor = Theme.Text,
                Font = new Font("Consolas", 9.5f),
                Height = Theme.Px(420),
                Dock = DockStyle.Fill,
                AccessibleName = "Protokoll",
                Margin = Theme.Pad(0, 0, 0, 12)
            };
            logBox.HandleCreated += delegate { Theme.UseDarkScrollBars(logBox); };

            return CreatePage(
                "Protokoll",
                "Ausgabe aller Spiegelungen seit dem Start von YFMirror. Hilft bei der Fehlersuche. Enthält Gerätenamen und Seriennummern.",
                new Card(
                    "scrcpy-Ausgabe",
                    logBox,
                    Theme.Row(
                        new PillButton("Alles kopieren", ButtonKind.Primary, CopyLog),
                        new PillButton("Leeren", ButtonKind.Secondary, delegate
                        {
                            sessionLog.Clear();
                            logBox.DeselectAll();
                            RefreshLogUi();
                        }))));
        }

        private void CopyLog()
        {
            string text = sessionLog.GetText();
            if (text.Length == 0) return;
            try
            {
                Clipboard.SetText(text);
            }
            catch (ExternalException)
            {
                sessionLog.Add("YFMirror", "Kopieren fehlgeschlagen: Die Zwischenablage ist gerade belegt.");
                RefreshLogUi();
            }
        }

        // Keeps the text while something is selected, otherwise the selection would be lost.
        private void RefreshLogUi()
        {
            int version = sessionLog.Version;
            if (!logBox.Visible || version == shownLogVersion || logBox.SelectionLength > 0) return;
            shownLogVersion = version;
            logBox.Text = sessionLog.GetText();
            logBox.SelectionStart = logBox.TextLength;
            logBox.ScrollToCaret();
        }
    }
}
