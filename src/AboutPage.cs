using System;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;

namespace RdsShadow
{
    internal static class AboutPage
    {
        private static PictureBox Picture(string resource, int size)
        {
            Bitmap bitmap;
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource))
            using (var image = Image.FromStream(stream)) bitmap = new Bitmap(image);
            var box = new PictureBox { Image = bitmap, Width = size, Height = size, SizeMode = PictureBoxSizeMode.Zoom, Margin = new Padding(0, 0, 18, 0) };
            box.Disposed += (s, e) => bitmap.Dispose();
            return box;
        }
        private static Label Text(string text, bool secondary = false)
        {
            return new Label { Text = text, AutoSize = true, MaximumSize = new Size(850, 0),
                ForeColor = secondary ? SystemColors.GrayText : SystemColors.ControlText, Margin = new Padding(0, 0, 0, 10) };
        }
        private static LinkLabel Link(string text, string address)
        {
            var link = new LinkLabel { Text = text, AutoSize = true, Margin = new Padding(0, 0, 0, 10) };
            link.LinkClicked += (s, e) => {
                try { using (Process.Start(new ProcessStartInfo { FileName = address, UseShellExecute = true })) { } }
                catch (Exception ex) { MessageBox.Show(link.FindForm(), L.T("Не удалось открыть ссылку.\n") + ex.Message, "RDS Shadow"); }
            };
            return link;
        }
        public static TabPage Create()
        {
            var page = new TabPage(L.T("О программе"));
            var content = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true,
                FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(24) };
            var header = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 18) };
            header.Controls.Add(Picture("RdsShadow.AppImage", 88));
            var heading = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
            var title = Text("RDS Shadow"); var titleFont = new Font(SystemFonts.MessageBoxFont.FontFamily, 23, FontStyle.Bold);
            title.Font = titleFont; title.Disposed += (s, e) => titleFont.Dispose();
            heading.Controls.Add(title); heading.Controls.Add(Text(L.T("Версия ") + UpdateClient.Current.ToString(3)));
            header.Controls.Add(heading); content.Controls.Add(header);
            content.Controls.Add(Text(L.T("Помощник системного администратора для поддержки пользователей терминального сервера.")));
            content.Controls.Add(Link(L.T("Исходный код на GitHub"), UpdateRules.Repository));
            content.Controls.Add(Link(L.T("Лицензия MIT"), UpdateRules.Repository + "/blob/main/LICENSE"));
            var author = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 24, 0, 8) };
            author.Controls.Add(Picture("RdsShadow.AuthorImage", 40));
            var details = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
            details.Controls.Add(Text(L.T("Автор и правообладатель: Король Александр Валерьевич"), true));
            details.Controls.Add(Text(L.T("Разработка и сопровождение: ИТИОС\nИП Король Александр Валерьевич\nИНН 161600840452 · ОГРНИП 325169000219830"), true));
            author.Controls.Add(details); content.Controls.Add(author);
            content.Controls.Add(Link(L.T("Техническая поддержка: support@itios.ru"), "mailto:support@itios.ru"));
            page.Controls.Add(content); return page;
        }
    }
}
