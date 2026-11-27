using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace CompareTool
{
    /// <summary>"JSON 格式化" 页签：左边原始 JSON，右边格式化结果。</summary>
    public class JsonPanel : UserControl
    {
        private const string ReadyText = "就绪。在左侧粘贴 JSON 字符串，右侧会自动显示格式化结果（也可以按 F5）。";

        // 启动时左侧默认显示的示例 JSON
        private const string SampleJson =
            "{\"id\":1001,\"name\":\"张三\",\"active\":true,\"score\":98.5,\"tags\":[\"admin\",\"dev\"]," +
            "\"address\":{\"city\":\"上海\",\"street\":\"人民路 100 号\",\"zip\":null}," +
            "\"orders\":[{\"orderId\":\"A001\",\"amount\":199.9},{\"orderId\":\"A002\",\"amount\":59}]}";

        private PlainRichTextBox _input;
        private PlainRichTextBox _output;
        private ToolStripComboBox _indentBox;
        private ToolStripButton _btnAuto;
        private ToolStripButton _btnUnwrap;
        private ToolStripButton _btnGotoError;
        private ToolStripStatusLabel _status;
        private SplitContainer _split;

        private readonly Timer _autoTimer = new Timer();
        private readonly Timer _gutterTimer = new Timer();
        private string _outputText = "";
        private JsonFormatException _lastError;

        // 折叠相关
        private FoldGutter _gutter;
        private JsonNode _dom;
        private FoldRenderResult _render;
        private readonly Dictionary<int, FoldLine> _foldByLine = new Dictionary<int, FoldLine>();
        private readonly HashSet<string> _collapsed = new HashSet<string>(StringComparer.Ordinal);
        private int _lastScrollY = int.MinValue;

        public JsonPanel()
        {
            Dock = DockStyle.Fill;
            Font = new Font("Microsoft YaHei UI", 9f);
            BuildUi();

            _autoTimer.Interval = 400;
            _autoTimer.Tick += delegate { _autoTimer.Stop(); RunFormat(false); };

            // 滚动时重画折叠按钮
            _gutterTimer.Interval = 40;
            _gutterTimer.Tick += delegate
            {
                if (_render == null || !_output.IsHandleCreated || !Visible) return;
                int y = _output.GetScrollPos().Y;
                if (y != _lastScrollY)
                {
                    _lastScrollY = y;
                    _gutter.Invalidate();
                }
            };
            _gutterTimer.Start();

            // 放一段默认示例，界面显示出来后立即格式化
            _input.Text = SampleJson;
            Load += delegate { RunFormat(false); };
        }

        private void BuildUi()
        {
            var tool = new ToolStrip();
            tool.GripStyle = ToolStripGripStyle.Hidden;
            tool.Padding = new Padding(4, 2, 4, 2);

            var btnFormat = new ToolStripButton("格式化 (F5)");
            btnFormat.Font = new Font(Font, FontStyle.Bold);
            btnFormat.Click += delegate { RunFormat(true); };

            _indentBox = new ToolStripComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AutoSize = false, Width = 110 };
            _indentBox.Items.AddRange(new object[] { "缩进 2 个空格", "缩进 4 个空格", "缩进 Tab", "压缩成一行" });
            _indentBox.SelectedIndex = 0;
            _indentBox.SelectedIndexChanged += delegate { RunFormat(false); };

            _btnAuto = new ToolStripButton("自动格式化") { CheckOnClick = true, Checked = true };
            _btnUnwrap = new ToolStripButton("自动去除转义") { CheckOnClick = true, Checked = true };
            _btnUnwrap.ToolTipText = "输入是被转义成字符串的 JSON（例如 \"{\\\"a\\\":1}\"）时，自动还原后再格式化";
            _btnUnwrap.CheckedChanged += delegate { RunFormat(false); };

            _btnGotoError = new ToolStripButton("定位错误") { Enabled = false };
            _btnGotoError.Click += delegate { GotoError(); };

            var btnExpandAll = new ToolStripButton("全部展开");
            btnExpandAll.Click += delegate
            {
                if (_dom == null) return;
                _collapsed.Clear();
                RenderOutput(0);
            };
            var btnCollapseAll = new ToolStripButton("全部折叠");
            btnCollapseAll.Click += delegate
            {
                if (_dom == null) return;
                _collapsed.Clear();
                JsonDom.CollectContainerPaths(_dom, _collapsed, false);
                RenderOutput(0);
            };

            var btnCopy = new ToolStripButton("复制结果");
            btnCopy.Click += delegate { CopyOutput(); };
            var btnClear = new ToolStripButton("清空");
            btnClear.Click += delegate
            {
                _input.Clear();
                _collapsed.Clear();
                SetOutput(null);
                SetStatus(ReadyText, false);
            };

            tool.Items.AddRange(new ToolStripItem[]
            {
                btnFormat, new ToolStripSeparator(),
                _indentBox, _btnAuto, _btnUnwrap, new ToolStripSeparator(),
                _btnGotoError, new ToolStripSeparator(),
                btnExpandAll, btnCollapseAll, new ToolStripSeparator(),
                btnCopy, btnClear
            });

            _input = new PlainRichTextBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None };
            _input.TextChanged += delegate
            {
                if (!_btnAuto.Checked) return;
                _autoTimer.Stop();
                _autoTimer.Start();
            };

            _output = new PlainRichTextBox
            {
                Dock = DockStyle.Fill,
                BorderStyle = BorderStyle.None,
                ReadOnly = true,
                BackColor = SystemColors.Window
            };

            _split = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Vertical,
                SplitterWidth = 6
            };

            // 左侧：原始 JSON
            var btnOpen = new Button { Text = "打开文件...", Dock = DockStyle.Right, Width = 90 };
            btnOpen.Click += delegate { OpenFile(); };
            var btnPaste = new Button { Text = "粘贴", Dock = DockStyle.Right, Width = 70 };
            btnPaste.Click += delegate
            {
                _input.Focus();
                _input.SelectAll();
                _input.PastePlain();
            };
            _split.Panel1.Controls.Add(BuildSide("原始 JSON", _input, btnPaste, btnOpen));

            // 右侧：格式化结果
            var btnSave = new Button { Text = "另存为...", Dock = DockStyle.Right, Width = 90 };
            btnSave.Click += delegate { SaveOutput(); };
            var btnCopy2 = new Button { Text = "复制", Dock = DockStyle.Right, Width = 70 };
            btnCopy2.Click += delegate { CopyOutput(); };
            _split.Panel2.Controls.Add(BuildSide("格式化结果（点击左侧 [-] / [+] 或灰色的 … 可折叠 / 展开）", _output, btnCopy2, btnSave));

            // 折叠按钮栏，放在结果框左边
            _gutter = new FoldGutter { Dock = DockStyle.Left, Width = 18, BackColor = Color.FromArgb(245, 245, 245) };
            _gutter.Paint += Gutter_Paint;
            _gutter.MouseDown += Gutter_MouseDown;
            _gutter.MouseMove += Gutter_MouseMove;
            _output.Parent.Controls.Add(_gutter);
            _output.Resize += delegate { _gutter.Invalidate(); };
            _output.VScroll += delegate { _gutter.Invalidate(); };
            _output.MouseUp += Output_MouseUp;

            var statusStrip = new StatusStrip();
            _status = new ToolStripStatusLabel { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
            statusStrip.Items.Add(_status);

            Controls.Add(_split);
            Controls.Add(tool);
            Controls.Add(statusStrip);

            Load += delegate { _split.SplitterDistance = (_split.Width - _split.SplitterWidth) / 2; };
            Resize += delegate
            {
                if (_split.Width > 100) _split.SplitterDistance = (_split.Width - _split.SplitterWidth) / 2;
            };

            SetStatus(ReadyText, false);
        }

        private Control BuildSide(string title, PlainRichTextBox editor, Button button1, Button button2)
        {
            var panel = new Panel { Dock = DockStyle.Fill };
            var top = new Panel { Dock = DockStyle.Top, Height = 32, Padding = new Padding(4, 3, 4, 3) };
            var header = new Label
            {
                Text = title,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font(Font, FontStyle.Bold)
            };
            top.Controls.Add(header);
            top.Controls.Add(button1);
            top.Controls.Add(button2);

            var border = new Panel { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle };
            border.Controls.Add(editor);

            panel.Controls.Add(border);
            panel.Controls.Add(top);
            return panel;
        }

        /// <summary>由主窗体在本页签激活时调用，处理快捷键。</summary>
        public bool HandleKey(Keys keyData)
        {
            if (keyData == Keys.F5)
            {
                RunFormat(true);
                return true;
            }
            return false;
        }

        private string CurrentIndent()
        {
            switch (_indentBox.SelectedIndex)
            {
                case 1: return "    ";
                case 2: return "\t";
                case 3: return null;
                default: return "  ";
            }
        }

        /// <param name="manual">手动触发（按钮 / F5）时，出错会自动把光标移到出错位置。</param>
        private void RunFormat(bool manual)
        {
            _autoTimer.Stop();
            string input = _input.Text;
            if (input.Trim().Length == 0)
            {
                SetOutput(null);
                SetStatus(ReadyText, false);
                return;
            }

            try
            {
                JsonFormatResult r = JsonFormatter.Format(input, CurrentIndent(), _btnUnwrap.Checked);
                _lastError = null;
                _btnGotoError.Enabled = false;

                _outputText = r.Text;
                if (CurrentIndent() == null)
                {
                    // 压缩成一行时不需要折叠
                    _dom = null;
                    _render = null;
                    _gutter.Visible = false;
                    _output.Rtf = JsonFormatter.ToRtf(r.Text, r.Spans, _output.Font.Name, _output.Font.Size);
                }
                else
                {
                    _dom = JsonDom.Parse(r.Text);
                    _gutter.Visible = true;
                    RenderOutput(0);
                }

                string msg = "JSON 格式正确。";
                if (r.UnwrapCount > 0) msg += "（输入是被转义的 JSON 字符串，已自动去除 " + r.UnwrapCount + " 层转义）";
                msg += "   结果共 " + (CountLines(r.Text)) + " 行，" + r.Text.Length + " 个字符。";
                SetStatus(msg, false);
            }
            catch (JsonFormatException ex)
            {
                _lastError = ex;
                _btnGotoError.Enabled = true;
                SetOutput(null);
                SetStatus(string.Format("JSON 格式错误：第 {0} 行，第 {1} 列：{2}。   点击工具栏 \"定位错误\" 可跳到出错位置。",
                    ex.Line, ex.Column, ex.Message), true);
                if (manual) GotoError();
            }
        }

        private static int CountLines(string text)
        {
            int n = 1;
            foreach (char c in text) if (c == '\n') n++;
            return n;
        }

        private void GotoError()
        {
            if (_lastError == null) return;
            int pos = Math.Min(_lastError.Position, _input.TextLength);
            int len = pos < _input.TextLength ? 1 : 0;
            _input.Focus();
            _input.Select(pos, len);
            _input.ScrollToCaret();
        }

        // ------------------------------------------------------------------ 折叠

        /// <summary>按当前折叠状态重新生成右侧内容，并把第 anchorLine 行滚动到顶部。</summary>
        private void RenderOutput(int anchorLine)
        {
            if (_dom == null) return;
            _render = JsonFoldRenderer.Render(_dom, CurrentIndent() ?? "  ", _collapsed);
            _foldByLine.Clear();
            foreach (FoldLine f in _render.Folds) _foldByLine[f.Line] = f;

            _output.BeginUpdate();
            try
            {
                _output.Rtf = JsonFormatter.ToRtf(_render.Text, _render.Spans, _output.Font.Name, _output.Font.Size);
                int line = Math.Max(0, Math.Min(anchorLine, _render.LineStarts.Length - 1));
                _output.Select(_render.LineStarts[line], 0);
                _output.ScrollToLine(_output.GetLineFromCharIndex(_render.LineStarts[line]));
            }
            finally
            {
                _output.EndUpdate();
            }
            _lastScrollY = int.MinValue;
            _gutter.Invalidate();
        }

        private void ToggleFold(FoldLine fold)
        {
            int top = TopLine();
            if (fold.Collapsed) _collapsed.Remove(fold.Node.Path);
            else _collapsed.Add(fold.Node.Path);
            // 被点击的行在可见区域内，它上面的行内容不变，所以保持同一顶部行即可让画面不跳动
            RenderOutput(Math.Min(top, fold.Line));
        }

        private static int LineOf(int[] starts, int charIndex)
        {
            int i = Array.BinarySearch(starts, charIndex);
            if (i < 0) i = ~i - 1;
            return Math.Max(0, i);
        }

        private int TopLine()
        {
            return LineOf(_render.LineStarts, _output.FirstVisibleCharIndex);
        }

        /// <summary>当前可见的可折叠行及其按钮的 Y 坐标。</summary>
        private List<KeyValuePair<FoldLine, int>> VisibleFolds()
        {
            var list = new List<KeyValuePair<FoldLine, int>>();
            if (_render == null || _render.Folds.Count == 0) return list;

            int topLine = TopLine();
            int bottomChar = _output.GetCharIndexFromPosition(new Point(1, Math.Max(1, _output.ClientSize.Height - 1)));
            int bottomLine = LineOf(_render.LineStarts, bottomChar);

            // 二分找到第一个 Line >= topLine 的折叠行
            List<FoldLine> folds = _render.Folds;
            int lo = 0, hi = folds.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (folds[mid].Line < topLine) lo = mid + 1; else hi = mid;
            }
            for (int i = lo; i < folds.Count && folds[i].Line <= bottomLine; i++)
            {
                int y = _output.GetPositionFromCharIndex(_render.LineStarts[folds[i].Line]).Y;
                list.Add(new KeyValuePair<FoldLine, int>(folds[i], y));
            }
            return list;
        }

        private void Gutter_Paint(object sender, PaintEventArgs e)
        {
            if (_render == null) return;
            int lineH = _output.Font.Height;
            const int box = 9;
            using (var pen = new Pen(Color.FromArgb(120, 120, 120)))
            using (var bg = new SolidBrush(Color.White))
            {
                foreach (KeyValuePair<FoldLine, int> kv in VisibleFolds())
                {
                    int x = (_gutter.Width - box) / 2;
                    int y = kv.Value + (lineH - box) / 2;
                    e.Graphics.FillRectangle(bg, x, y, box - 1, box - 1);
                    e.Graphics.DrawRectangle(pen, x, y, box - 1, box - 1);
                    int mid = y + (box - 1) / 2;
                    e.Graphics.DrawLine(pen, x + 2, mid, x + box - 3, mid);           // 横线 "-"
                    if (kv.Key.Collapsed)
                    {
                        int cx = x + (box - 1) / 2;
                        e.Graphics.DrawLine(pen, cx, y + 2, cx, y + box - 3);         // 竖线，组成 "+"
                    }
                }
            }
        }

        private FoldLine FoldAtGutterY(int mouseY)
        {
            int lineH = _output.Font.Height;
            foreach (KeyValuePair<FoldLine, int> kv in VisibleFolds())
            {
                if (mouseY >= kv.Value && mouseY < kv.Value + lineH) return kv.Key;
            }
            return null;
        }

        private void Gutter_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            FoldLine f = FoldAtGutterY(e.Y);
            if (f != null) ToggleFold(f);
        }

        private void Gutter_MouseMove(object sender, MouseEventArgs e)
        {
            _gutter.Cursor = FoldAtGutterY(e.Y) != null ? Cursors.Hand : Cursors.Default;
        }

        /// <summary>点击折叠后的灰色 "… N 个属性" 时展开。</summary>
        private void Output_MouseUp(object sender, MouseEventArgs e)
        {
            if (_render == null || e.Button != MouseButtons.Left || _output.SelectionLength > 0) return;
            int idx = _output.SelectionStart;
            FoldLine f;
            if (!_foldByLine.TryGetValue(LineOf(_render.LineStarts, idx), out f) || !f.Collapsed) return;
            if (idx >= f.PlaceholderStart && idx <= f.PlaceholderStart + f.PlaceholderLength) ToggleFold(f);
        }

        private void SetOutput(string text)
        {
            _dom = null;
            _render = null;
            if (_gutter != null) _gutter.Invalidate();
            _outputText = text ?? "";
            _output.Clear();
            if (text != null) _output.Text = text;
        }

        private void SetStatus(string text, bool isError)
        {
            _status.Text = text;
            _status.ForeColor = isError ? Color.Firebrick : SystemColors.ControlText;
        }

        private void CopyOutput()
        {
            if (_outputText.Length == 0)
            {
                SetStatus("没有可复制的结果。", true);
                return;
            }
            Clipboard.SetText(_outputText.Replace("\n", Environment.NewLine));
            SetStatus("已复制格式化结果到剪贴板。", false);
        }

        private void OpenFile()
        {
            using (var dlg = new OpenFileDialog())
            {
                dlg.Filter = "JSON 文件 (*.json;*.txt)|*.json;*.txt|所有文件 (*.*)|*.*";
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    _collapsed.Clear();
                    _input.Text = File.ReadAllText(dlg.FileName, Encoding.UTF8);
                    RunFormat(true);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, ex.Message, "打开文件", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private void SaveOutput()
        {
            if (_outputText.Length == 0)
            {
                SetStatus("没有可保存的结果。", true);
                return;
            }
            using (var dlg = new SaveFileDialog())
            {
                dlg.Filter = "JSON 文件 (*.json)|*.json|所有文件 (*.*)|*.*";
                dlg.FileName = "formatted.json";
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    File.WriteAllText(dlg.FileName, _outputText.Replace("\n", Environment.NewLine), new UTF8Encoding(false));
                    SetStatus("已保存到 " + dlg.FileName, false);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, ex.Message, "保存文件", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }
    }
}
