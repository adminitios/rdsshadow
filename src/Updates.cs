using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RdsShadow
{
    internal static class UpdateClient
    {
        public static string LastCheckStatus { get; set; } = L.T("Проверка обновлений ещё не выполнялась.");
        public static Version Current => Assembly.GetExecutingAssembly().GetName().Version;
        private static async Task<byte[]> Get(string address, int limit, CancellationToken token)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
            deadline.CancelAfter(TimeSpan.FromSeconds(90)); token = deadline.Token;
            using (var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false })
            using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(90) })
            {
                client.DefaultRequestHeaders.UserAgent.ParseAdd("RDS-Shadow/" + Current.ToString(3));
                var uri = new Uri(address);
                for (int redirects = 0; redirects < 5; redirects++)
                {
                    using (var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false))
                    {
                        if ((int)response.StatusCode >= 300 && (int)response.StatusCode < 400)
                        {
                            if (response.Headers.Location == null) throw new IOException(L.T("GitHub вернул некорректное перенаправление."));
                            var next = new Uri(uri, response.Headers.Location);
                            if (!UpdateRules.AllowedDownloadRedirect(next)) throw new IOException(L.T("Загрузка перенаправлена за пределы GitHub."));
                            uri = next; continue;
                        }
                        if (!response.IsSuccessStatusCode) throw new IOException("GitHub HTTP " + (int)response.StatusCode + L.T(". Повторите проверку позже."));
                        if (response.Content.Headers.ContentLength > limit) throw new IOException(L.T("Файл обновления превышает допустимый размер."));
                        using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var result = new MemoryStream())
                        {
                            var buffer = new byte[16384]; int count;
                            while ((count = await input.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false)) != 0)
                            {
                                if (result.Length + count > limit) throw new IOException(L.T("Файл обновления превышает допустимый размер."));
                                result.Write(buffer, 0, count);
                            }
                            return result.ToArray();
                        }
                    }
                }
                throw new IOException(L.T("Слишком много перенаправлений GitHub."));
            }
            }
        }
        public static async Task<UpdateCandidate> Check(bool previews, CancellationToken token)
        {
            byte[] data = await Get("https://api.github.com/repos/adminitios/rdsshadow/releases?per_page=100", 4 * 1024 * 1024, token).ConfigureAwait(false);
            using (var stream = new MemoryStream(data))
            {
                var candidate = UpdateRules.Select((PublicRelease[])new DataContractJsonSerializer(typeof(PublicRelease[])).ReadObject(stream), Current, previews);
                LastCheckStatus = candidate == null ? L.T("Новых выпусков в выбранном канале нет.") : L.T("Доступна версия ") + candidate.Version + (candidate.Prerelease ? " (Pre-release)." : ".");
                return candidate;
            }
        }
        public static async Task<string> Download(UpdateCandidate candidate, CancellationToken token)
        {
            byte[] sums = await Get(candidate.Checksums.Url, 128 * 1024, token).ConfigureAwait(false);
            string digest = UpdateRules.Checksum(Encoding.UTF8.GetString(sums).TrimStart('\ufeff'), candidate.Installer.Name);
            if (!string.IsNullOrEmpty(candidate.Installer.Digest)
                && !string.Equals(candidate.Installer.Digest, "sha256:" + digest, StringComparison.OrdinalIgnoreCase))
                throw new IOException(L.T("Контрольные суммы GitHub не совпадают."));
            byte[] data = await Get(candidate.Installer.Url, 64 * 1024 * 1024, token).ConfigureAwait(false);
            using (var stream = new MemoryStream(data))
                if (data.LongLength != candidate.Installer.Size || !UpdateRules.HashMatches(stream, digest))
                    throw new IOException(L.T("Проверка SHA-256 не пройдена. Установщик не будет запущен."));
            AppPaths.SecureFolder(AppPaths.SharedFolder);
            string folder = Path.Combine(AppPaths.SharedFolder, "Updates"); AppPaths.SecureFolder(folder);
            folder = Path.Combine(folder, Guid.NewGuid().ToString("N")); AppPaths.SecureFolder(folder);
            string path = Path.Combine(folder, candidate.Installer.Name);
            using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { output.Write(data, 0, data.Length); output.Flush(true); }
            // Bind the later launch to the verified digest, never to a user-provided path.
            using (var input = File.OpenRead(path))
                if (!UpdateRules.HashMatches(input, digest)) throw new IOException(L.T("Сохранённый установщик не прошёл проверку."));
            return path;
        }
        internal static ProcessStartInfo InstallerStartInfo(string installer)
        {
            string folder = AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
            bool portable = AppPaths.IsPortable();
            if (!portable && !File.Exists(Path.Combine(folder, "installed.mode")))
                throw new InvalidOperationException(L.T("Не определён режим установки. Используйте установщик вручную."));
            using (var self = Process.GetCurrentProcess())
                return new ProcessStartInfo {
                    FileName = installer,
                    // Already elevated. ShellExecute can wait for installer UI initialization,
                    // while the installer waits for this process to exit: use CreateProcess directly.
                    UseShellExecute = false,
                    Arguments = "/UPDATE /RESTART /WAITPID=" + self.Id + (portable ? " /PORTABLE" : "") + " /D=" + folder
                };
        }
        public static void Install(string installer)
        {
            using (Process.Start(InstallerStartInfo(installer))) { }
        }

    }

    internal sealed class UpdateForm : SystemForm
    {
        private readonly Label info = new Label { Dock = DockStyle.Fill, Padding = new Padding(18) };
        private readonly Button install = new Button { Text = L.T("Скачать и установить"), AutoSize = true, Enabled = false };
        private readonly CancellationTokenSource cancellation = new CancellationTokenSource();
        private UpdateCandidate candidate;
        public UpdateForm(bool previews)
        {
            Text = L.T("Обновления RDS Shadow"); ClientSize = new Size(560, 220);
            StartPosition = FormStartPosition.CenterParent; MinimizeBox = false; MaximizeBox = false;
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 50, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8) };
            var close = new Button { Text = L.T("Закрыть"), AutoSize = true, DialogResult = DialogResult.Cancel };
            buttons.Controls.Add(close); buttons.Controls.Add(install); Controls.Add(info); Controls.Add(buttons); CancelButton = close;
            info.Text = L.T("Установлена версия ") + UpdateClient.Current.ToString(3) + L.T(". Проверка GitHub…");
            Shown += async (s, e) => {
                try
                {
                    candidate = await UpdateClient.Check(previews, cancellation.Token);
                    if (IsDisposed) return;
                    info.Text = candidate == null ? L.T("Новых выпусков в выбранном канале нет. Установлена версия ") + UpdateClient.Current.ToString(3) + "."
                        : L.T("Доступна версия ") + candidate.Version + (candidate.Prerelease ? L.T(" (предварительный выпуск)") : "")
                            + L.T(".\n\nУстановщик будет скачан с GitHub и проверен по SHA-256. Установка запускается только после вашего подтверждения.");
                    install.Enabled = candidate != null;
                }
                catch (OperationCanceledException) { if (!IsDisposed) info.Text = L.T("Проверка отменена или истекло время ожидания."); }
                catch (Exception ex) { if (!IsDisposed) info.Text = L.T("Не удалось проверить обновления: ") + ex.Message; }
            };
            install.Click += async (s, e) => {
                if (MessageBox.Show(this, L.T("Перед установкой закройте RDS Shadow у других администраторов. Эта копия закроется и запустится снова после успешной установки. Несохранённые изменения настроек будут потеряны. Продолжить?"),
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                install.Enabled = false; info.Text = L.T("Загрузка и проверка установщика…");
                try
                {
                    string file = await UpdateClient.Download(candidate, cancellation.Token);
                    if (IsDisposed || cancellation.IsCancellationRequested) return;
                    UpdateClient.Install(file); Application.Exit();
                }
                catch (OperationCanceledException) { if (!IsDisposed) { info.Text = L.T("Загрузка отменена или истекло время ожидания."); install.Enabled = true; } }
                catch (Exception ex) { if (!IsDisposed) { info.Text = L.T("Обновление не установлено: ") + ex.Message; install.Enabled = true; } }
            };
            FormClosed += (s, e) => cancellation.Cancel();
        }
    }
}
