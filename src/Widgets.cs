using System;
using System.Drawing;
using System.Windows.Forms;

namespace RdsShadow
{
    internal sealed class SmoothGrid : DataGridView
    {
        public SmoothGrid() { DoubleBuffered = true; }
    }
    internal static class SearchField
    {
        public static Control Wrap(TextBox input)
        {
            var panel = new Panel { Width = input.Width, Height = input.PreferredHeight + 8, Margin = input.Margin,
                BorderStyle = BorderStyle.FixedSingle, BackColor = SystemColors.Window, Padding = new Padding(3) };
            var clear = new Button { Text = "×", Width = 25, Dock = DockStyle.Right, FlatStyle = FlatStyle.Flat,
                TabStop = true, AccessibleName = L.T("Очистить поиск"), BackColor = SystemColors.Window,
                ForeColor = SystemColors.GrayText, Cursor = Cursors.Hand };
            clear.FlatAppearance.BorderSize = 0;
            input.BorderStyle = BorderStyle.None; input.Dock = DockStyle.Fill; input.Margin = Padding.Empty;
            var tip = new ToolTip(); tip.SetToolTip(clear, L.T("Очистить поиск"));
            clear.Enabled = input.TextLength != 0;
            clear.Click += (s, e) => { input.Clear(); input.Focus(); };
            input.TextChanged += (s, e) => clear.Enabled = input.TextLength != 0;
            panel.Disposed += (s, e) => tip.Dispose();
            panel.Controls.Add(input); panel.Controls.Add(clear); return panel;
        }
    }
    internal sealed class FooterStatus : UserControl
    {
        private readonly Label time = Block(), observation = Block(), shadow = Block();
        private readonly ToolTip hint = new ToolTip();
        private static Label Block() => new Label { Dock = DockStyle.Fill, AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(7, 0, 7, 0), Margin = new Padding(2),
            BackColor = SystemColors.ControlLight, ForeColor = SystemColors.ControlText };
        public FooterStatus()
        {
            Dock = DockStyle.Bottom; Height = 34; DoubleBuffered = true;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
            layout.Controls.Add(time, 0, 0); layout.Controls.Add(observation, 1, 0); layout.Controls.Add(shadow, 2, 0);
            Controls.Add(layout); Updated(null, L.T("Статус shadow ещё не прочитан"));
            Disposed += (s, e) => hint.Dispose();
        }
        private void Set(Label label, string value, string detail)
        {
            if (label.Text != value) label.Text = value;
            if (hint.GetToolTip(label) != detail) hint.SetToolTip(label, detail);
            label.AccessibleDescription = detail;
        }
        public void Updated(DateTime? at, string limitation)
        {
            time.ForeColor = SystemColors.ControlText;
            Set(time, L.T("Обновлено ") + (at.HasValue ? at.Value.ToString("T") : "—"), L.T("Время последнего успешного обновления"));
            Set(observation, L.T("~ по наблюдению программы"), L.T("Приблизительная длительность наблюдаемого состояния"));
            Set(shadow, limitation == null ? L.T("Shadow: данные прочитаны") : L.T("Shadow: неполные данные"), limitation ?? L.T("Состояние shadow по журналу сервера"));
        }
        public void Error(string detail)
        {
            time.ForeColor = SystemInformation.HighContrast ? SystemColors.ControlText : Color.Firebrick;
            Set(time, L.T("Данные не обновлены"), detail);
            Set(observation, L.T("Подключение заблокировано"), detail);
            Set(shadow, L.T("Shadow: неполные данные"), detail);
        }
    }
}
