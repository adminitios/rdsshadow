using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RdsShadow
{
    internal sealed class MessageForm : SystemForm
    {
        private readonly TextBox message = new TextBox { Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, MaxLength = 32767 };
        private readonly NumericUpDown timeout = new NumericUpDown { Minimum = 1, Maximum = 86400, Value = 60, Width = 90 };
        private readonly CheckBox wait = new CheckBox { Text = L.T("Ждать подтверждения"), AutoSize = true };
        private readonly TextBox results = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill };
        private bool sending;
        private readonly CancellationTokenSource cancellation = new CancellationTokenSource();
        private readonly List<Session> recipients;
        public MessageForm(List<Session> targets, string scope)
        {
            recipients = targets;
            Text = L.T("Сообщение"); Size = new Size(720, 600); MinimumSize = new Size(600, 500); StartPosition = FormStartPosition.CenterParent;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 5 };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 60));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 40));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var summary = new TextBox { TabStop = false, ReadOnly = true, Multiline = true, Height = 75, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical,
                Text = scope + " · " + L.T("Сеансов: ") + recipients.Count + Environment.NewLine + string.Join(", ", recipients.Select(s => s.Account + " [" + s.Id + "]")) };
            var options = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(0, 8, 0, 8) };
            options.Controls.Add(new Label { Text = L.T("Время показа, сек."), AutoSize = true, Margin = new Padding(3, 5, 6, 0) }); options.Controls.Add(timeout); options.Controls.Add(wait);
            var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
            var close = Ui.Button(L.T("Закрыть"), (s, e) => Close());
            Button send = null;
            send = Ui.Button(L.T("Отправить"), async (s, e) => await Send());
            send.Enabled = targets.Count > 0; buttons.Controls.Add(close); buttons.Controls.Add(send);
            layout.Controls.Add(summary, 0, 0); layout.Controls.Add(message, 0, 1); layout.Controls.Add(options, 0, 2); layout.Controls.Add(results, 0, 3); layout.Controls.Add(buttons, 0, 4); Controls.Add(layout);
            Shown += (s, e) => message.Focus();
            FormClosing += (s, e) => cancellation.Cancel();
            async Task Send()
            {
                if (sending || string.IsNullOrWhiteSpace(message.Text)) return;
                if (message.Text.IndexOf('\0') >= 0) { MessageBox.Show(this, L.T("Сообщение содержит недопустимый символ."), Text); return; }
                sending = true; send.Enabled = false; close.Text = L.T("Закрыть (отправленное не отзывается)"); options.Enabled = false; message.ReadOnly = true;
                results.Clear(); string body = message.Text; int seconds = (int)timeout.Value; bool awaitResponse = wait.Checked;
                try
                {
                    // Each send independently revalidates SID + ID + logon time. Never use a shell.
                    using (var throttle = new SemaphoreSlim(8))
                    {
                        await Task.WhenAll(recipients.Select(async target => {
                            await throttle.WaitAsync(cancellation.Token);
                            try
                            {
                                cancellation.Token.ThrowIfCancellationRequested();
                                int response = await Task.Run(() => { cancellation.Token.ThrowIfCancellationRequested(); return SessionOperations.SendMessage(target, "RDS Shadow · " + Environment.UserName, body, seconds, awaitResponse); });
                                string result = response == 1 ? L.T("Подтверждено пользователем") : response == 32000 ? L.T("Время ожидания истекло") : L.T("Передано Windows; подтверждение не запрошено");
                                if (!IsDisposed) results.AppendText(target.Account + " [" + target.Id + "]: " + result + Environment.NewLine);
                            }
                            catch (OperationCanceledException) { }
                            catch (Exception ex) { if (!IsDisposed) results.AppendText(target.Account + " [" + target.Id + "]: " + ex.Message + Environment.NewLine); }
                            finally { throttle.Release(); }
                        }));
                    }
                }
                catch (OperationCanceledException) { }
                finally { sending = false; if (!IsDisposed) { close.Text = L.T("Закрыть"); options.Enabled = true; message.ReadOnly = false; } }
                // A completed batch cannot be accidentally sent twice. Open a new message to resend.
            }
        }
    }
}
