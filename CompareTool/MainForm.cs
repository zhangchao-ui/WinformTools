using System;
using System.Drawing;
using System.Windows.Forms;

namespace CompareTool
{
    public class MainForm : Form
    {
        private readonly TabControl _tabs;
        private readonly ComparePanel _comparePanel;
        private readonly JsonPanel _jsonPanel;

        public MainForm()
        {
            Text = "开发小工具";
            Width = 1300;
            Height = 800;
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei UI", 9f);

            _comparePanel = new ComparePanel();
            _jsonPanel = new JsonPanel();

            var compareTab = new TabPage("文本比较");
            compareTab.Controls.Add(_comparePanel);
            var jsonTab = new TabPage("JSON 格式化");
            jsonTab.Controls.Add(_jsonPanel);

            _tabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(16, 5) };
            _tabs.TabPages.Add(compareTab);
            _tabs.TabPages.Add(jsonTab);
            Controls.Add(_tabs);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            bool handled = _tabs.SelectedIndex == 0
                ? _comparePanel.HandleKey(keyData)
                : _jsonPanel.HandleKey(keyData);
            return handled || base.ProcessCmdKey(ref msg, keyData);
        }
    }
}
