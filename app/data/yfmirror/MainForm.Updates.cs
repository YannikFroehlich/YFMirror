// Page "Updates" and the update banner: check, download and install.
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
    internal sealed partial class MainForm
    {
        // Updates page
        private Label updateStatusLabel;
        private Label updateDetailLabel;
        private AccentProgressBar updatePageProgress;
        private PillButton downloadUpdateButton;
        private PillButton openReleaseBrowserButton;
        private PillButton checkUpdatesButton;
        private UpdateCheckResult latestUpdateResult;
        private bool installingUpdate;
        private Card updateBannerCard;
        private Label updateBannerText;
        private AccentProgressBar updateBannerProgress;
        private PillButton bannerInstallButton;
        private PillButton bannerBrowserButton;
        private bool checkingUpdates;
        private bool bannerDismissed;
        private string latestReleaseUrl = "https://github.com/" + UpdateChecker.PrimaryRepo + "/releases";

        private Panel BuildUpdatesPage()
        {
            updateStatusLabel = new Label
            {
                AutoSize = true,
                Font = new Font("Segoe UI Semibold", 10.5f),
                ForeColor = Theme.Muted,
                Text = "Prüfe auf neue Versionen...",
                Margin = Theme.Pad(0, 0, 0, 4)
            };
            updateDetailLabel = Theme.Hint(
                "Installierte Version: " + UpdateChecker.FormatDisplayVersion(currentVersion),
                660);
            updatePageProgress = new AccentProgressBar { Visible = false };

            downloadUpdateButton = new PillButton("Jetzt aktualisieren", ButtonKind.Primary, InstallUpdateAsync);
            downloadUpdateButton.Visible = false;
            openReleaseBrowserButton = new PillButton("Im Browser öffnen", ButtonKind.Secondary, OpenLatestRelease);
            openReleaseBrowserButton.Visible = false;
            checkUpdatesButton = new PillButton("Jetzt prüfen", ButtonKind.Secondary, CheckUpdatesAsync);
            PillButton githubButton = new PillButton("GitHub Releases", ButtonKind.Secondary, OpenReleasesOverview);

            return CreatePage(
                "Updates",
                "Versionsstand, automatischer In-App-Updater und GitHub-Releases.",
                new Card(
                    "YFMirror-Version",
                    updateStatusLabel,
                    updateDetailLabel,
                    updatePageProgress,
                    Theme.Row(downloadUpdateButton, openReleaseBrowserButton, checkUpdatesButton, githubButton)),
                new Card(
                    "Über YFMirror",
                    Theme.Hint(
                        "YFMirror basiert auf scrcpy (Apache-2.0) mit eigener YF-Oberfläche im Stil von YFRemote, Geräte-Profilen, System-Tray-Modus und schwarzem Display-Padding.",
                        660)));
        }

        private void CheckUpdatesAsync()
        {
            if (checkingUpdates || IsDisposed) return;
            checkingUpdates = true;
            checkUpdatesButton.Enabled = false;
            checkUpdatesButton.Text = "Prüft...";
            updateStatusLabel.Text = "Prüfe auf neue Versionen...";
            updateStatusLabel.ForeColor = Theme.Muted;

            ThreadPool.QueueUserWorkItem(delegate
            {
                UpdateCheckResult result = UpdateChecker.Check(currentVersion);
                SafeUiInvoke(delegate
                {
                    checkingUpdates = false;
                    checkUpdatesButton.Enabled = true;
                    checkUpdatesButton.Text = "Jetzt prüfen";
                    ApplyUpdateResult(result);
                });
            });
        }

        private void ApplyUpdateResult(UpdateCheckResult result)
        {
            string installed = UpdateChecker.FormatDisplayVersion(currentVersion);

            if (!result.Success)
            {
                updateStatusLabel.Text = "Update-Prüfung fehlgeschlagen";
                updateStatusLabel.ForeColor = Theme.Warning;
                updateDetailLabel.Text = "Installiert: " + installed + " · " + result.ErrorMessage;
                downloadUpdateButton.Visible = false;
                return;
            }

            latestReleaseUrl = result.ReleaseUrl;
            latestUpdateResult = result;
            string latest = UpdateChecker.FormatDisplayVersion(result.LatestTag);
            string datePart = string.IsNullOrEmpty(result.PublishedAt) ? "" : " (vom " + result.PublishedAt + ")";
            bool canAutoInstall = !string.IsNullOrEmpty(result.DownloadUrl);

            if (result.UpdateAvailable)
            {
                updateStatusLabel.Text = "●  Neue Version verfügbar: " + latest;
                updateStatusLabel.ForeColor = Theme.Accent;
                updateDetailLabel.Text = canAutoInstall
                    ? "Du nutzt aktuell " + installed + ". Version " + latest + datePart + " kann direkt in der App heruntergeladen und installiert werden (" + result.AssetName + ")."
                    : "Du nutzt aktuell " + installed + ". Version " + latest + datePart + " steht auf GitHub bereit.";
                downloadUpdateButton.Text = canAutoInstall ? latest + " jetzt installieren" : latest + " öffnen";
                downloadUpdateButton.Visible = true;
                openReleaseBrowserButton.Visible = canAutoInstall;

                bannerInstallButton.Text = canAutoInstall ? latest + " jetzt installieren" : "Release öffnen";
                bannerBrowserButton.Visible = canAutoInstall;

                updatesNavButton.SetBadge("Neu", Theme.Accent);
                updateBannerText.Text = canAutoInstall
                    ? "Version " + latest + datePart + " ist verfügbar – direkt hier herunterladen, prüfen und automatisch neu starten (aktuell: " + installed + ")."
                    : "Version " + latest + datePart + " ist auf GitHub verfügbar (aktuell installiert: " + installed + ").";
                if (!bannerDismissed)
                {
                    updateBannerCard.Visible = true;
                }
            }
            else
            {
                updateStatusLabel.Text = "●  YFMirror ist aktuell";
                updateStatusLabel.ForeColor = Theme.Success;
                updateDetailLabel.Text = "Installiert: " + installed + " · Neuestes Release: " + latest + datePart;
                downloadUpdateButton.Visible = false;
                openReleaseBrowserButton.Visible = false;
                updatePageProgress.Visible = false;
                updateBannerProgress.Visible = false;
                updatesNavButton.SetBadge(null, Theme.Accent);
                updateBannerCard.Visible = false;
            }
        }

        private void SetUpdateProgressUi(bool active, int percent, string statusText, Color color)
        {
            updatePageProgress.Visible = active;
            updateBannerProgress.Visible = active;
            if (active)
            {
                updatePageProgress.Percent = percent;
                updateBannerProgress.Percent = percent;
            }
            updateStatusLabel.Text = statusText;
            updateStatusLabel.ForeColor = color;
            updateDetailLabel.Text = statusText;
            updateBannerText.Text = statusText;
        }

        private void InstallUpdateAsync()
        {
            if (installingUpdate) return;
            if (latestUpdateResult == null || string.IsNullOrEmpty(latestUpdateResult.DownloadUrl))
            {
                OpenLatestRelease();
                return;
            }

            if (!UpdateChecker.CanWriteToDirectory(AppDir))
            {
                SetUpdateProgressUi(
                    false,
                    0,
                    "Keine Schreibrechte im Programmordner (" + AppDir + "). Starte YFMirror als Administrator oder lade das Update im Browser herunter.",
                    Theme.Warning);
                return;
            }

            installingUpdate = true;
            downloadUpdateButton.Enabled = false;
            bannerInstallButton.Enabled = false;
            checkUpdatesButton.Enabled = false;
            SetUpdateProgressUi(true, 2, "Lade " + latestUpdateResult.AssetName + " herunter...", Theme.Accent);

            UpdateCheckResult target = latestUpdateResult;
            int myPid = Process.GetCurrentProcess().Id;

            ThreadPool.QueueUserWorkItem(delegate
            {
                string workRoot = Path.Combine(Path.GetTempPath(), "YFMirror-update-" + Guid.NewGuid().ToString("N"));
                try
                {
                    Directory.CreateDirectory(workRoot);
                    string zipPath = Path.Combine(workRoot, target.AssetName);

                    UpdateChecker.DownloadFileWithProgress(target.DownloadUrl, zipPath, currentVersion, delegate(long received, long total)
                    {
                        int pct = total > 0 ? Math.Min(80, Math.Max(2, (int)((received * 80L) / total))) : 40;
                        string mb = (received / (1024.0 * 1024.0)).ToString("0.0");
                        string msg = total > 0
                            ? "Lade " + target.AssetName + " herunter... " + ((int)((received * 100L) / total)) + " % (" + mb + " / " + (total / (1024.0 * 1024.0)).ToString("0.0") + " MB)"
                            : "Lade " + target.AssetName + " herunter... " + mb + " MB";
                        SafeUiInvoke(delegate { SetUpdateProgressUi(true, pct, msg, Theme.Accent); });
                    });

                    SafeUiInvoke(delegate { SetUpdateProgressUi(true, 85, "Prüfe SHA-256-Prüfsumme...", Theme.Accent); });
                    string sums = string.IsNullOrEmpty(target.ChecksumsUrl) ? "" : UpdateChecker.FetchText(target.ChecksumsUrl, currentVersion);
                    UpdateChecker.VerifyChecksum(sums, target.AssetName, zipPath);

                    SafeUiInvoke(delegate { SetUpdateProgressUi(true, 92, "Entpacke Update...", Theme.Accent); });
                    string extractDir = Path.Combine(workRoot, "extracted");
                    UpdateChecker.ExtractZipWithPowerShell(zipPath, extractDir);

                    string payloadDir = UpdateChecker.FindExtractedPayloadDir(extractDir);
                    if (string.IsNullOrEmpty(payloadDir) || !File.Exists(Path.Combine(payloadDir, "scrcpy.exe")))
                    {
                        throw new Exception("Entpacktes Archiv enthält keine vollständige YFMirror-Installation.");
                    }

                    SafeUiInvoke(delegate { SetUpdateProgressUi(true, 100, "Installiere Update und starte YFMirror neu...", Theme.Success); });
                    // Running mirror windows lock scrcpy.exe and its DLLs: the update would mix old and new files.
                    UpdateChecker.StopScrcpyIn(AppDir);
                    UpdateChecker.LaunchApplyScript(workRoot, payloadDir, AppDir, myPid, true).Dispose();

                    SafeUiInvoke(delegate { ExitApp(); });
                }
                catch (Exception ex)
                {
                    try { if (Directory.Exists(workRoot)) Directory.Delete(workRoot, true); } catch { }
                    SafeUiInvoke(delegate
                    {
                        installingUpdate = false;
                        downloadUpdateButton.Enabled = true;
                        bannerInstallButton.Enabled = true;
                        checkUpdatesButton.Enabled = true;
                        SetUpdateProgressUi(false, 0, "Update fehlgeschlagen: " + ex.Message, Theme.Danger);
                    });
                }
            });
        }

        private void DismissUpdateBanner()
        {
            bannerDismissed = true;
            updateBannerCard.Visible = false;
        }

        private void OpenLatestRelease()
        {
            OpenUrl(latestReleaseUrl);
        }

        private void OpenReleasesOverview()
        {
            OpenUrl("https://github.com/" + UpdateChecker.PrimaryRepo + "/releases");
        }

        private static void OpenUrl(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch
            {
            }
        }
    }
}
