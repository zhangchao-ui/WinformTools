using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CompareTool
{
    /// <summary>
    /// RichTextBox that always pastes plain text and exposes a few scroll helpers.
    /// </summary>
    public class PlainRichTextBox : RichTextBox
    {
        private const int WM_SETREDRAW = 0x000B;
        private const int WM_USER = 0x0400;
        private const int EM_GETFIRSTVISIBLELINE = 0x00CE;
        private const int EM_LINESCROLL = 0x00B6;
        private const int EM_GETSCROLLPOS = WM_USER + 221;
        private const int EM_SETSCROLLPOS = WM_USER + 222;
        private const int EM_SETEVENTMASK = WM_USER + 69;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref POINT lParam);

        private IntPtr _oldEventMask;

        public PlainRichTextBox()
        {
            DetectUrls = false;
            WordWrap = true;
            AcceptsTab = true;
            HideSelection = false;
            ScrollBars = RichTextBoxScrollBars.ForcedVertical;
            Font = new Font("Consolas", 10f);
            BuildContextMenu();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.V) || keyData == (Keys.Shift | Keys.Insert))
            {
                PastePlain();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        public void PastePlain()
        {
            if (ReadOnly) return;
            if (Clipboard.ContainsText())
            {
                Paste(DataFormats.GetFormat(DataFormats.UnicodeText));
            }
        }

        private void BuildContextMenu()
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add("撤销", null, delegate { Undo(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("剪切", null, delegate { Cut(); });
            menu.Items.Add("复制", null, delegate { Copy(); });
            menu.Items.Add("粘贴", null, delegate { PastePlain(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("全选", null, delegate { SelectAll(); });
            menu.Items.Add("清空", null, delegate { Clear(); });
            ContextMenuStrip = menu;
        }

        public void BeginUpdate()
        {
            SendMessage(Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
            _oldEventMask = SendMessage(Handle, EM_SETEVENTMASK, IntPtr.Zero, IntPtr.Zero);
        }

        public void EndUpdate()
        {
            SendMessage(Handle, EM_SETEVENTMASK, IntPtr.Zero, _oldEventMask);
            SendMessage(Handle, WM_SETREDRAW, new IntPtr(1), IntPtr.Zero);
            Invalidate();
        }

        public Point GetScrollPos()
        {
            var p = new POINT();
            SendMessage(Handle, EM_GETSCROLLPOS, IntPtr.Zero, ref p);
            return new Point(p.X, p.Y);
        }

        public void SetScrollPos(Point pt)
        {
            var p = new POINT();
            p.X = pt.X;
            p.Y = pt.Y;
            SendMessage(Handle, EM_SETSCROLLPOS, IntPtr.Zero, ref p);
        }

        public int FirstVisibleLine
        {
            get { return SendMessage(Handle, EM_GETFIRSTVISIBLELINE, IntPtr.Zero, IntPtr.Zero).ToInt32(); }
        }

        /// <summary>Character index at the top-left of the visible area.</summary>
        public int FirstVisibleCharIndex
        {
            get { return GetCharIndexFromPosition(new Point(1, 1)); }
        }

        /// <summary>Scroll so that the given (visual, i.e. wrapped) line becomes the first visible line.</summary>
        public void ScrollToLine(int line)
        {
            if (line < 0) line = 0;
            int delta = line - FirstVisibleLine;
            if (delta != 0) SendMessage(Handle, EM_LINESCROLL, IntPtr.Zero, new IntPtr(delta));
        }
    }
}
