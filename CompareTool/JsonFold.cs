using System;
using System.Collections.Generic;
using System.Text;
using System.Windows.Forms;

namespace CompareTool
{
    /// <summary>JSON 节点树（用于折叠显示）。标量保留原始文本。</summary>
    public class JsonNode
    {
        public bool IsContainer;
        public bool IsArray;
        public string Raw;              // 标量的原始文本
        public JsonTokenKind Kind;      // 标量类型
        public List<string> Keys;       // 对象的键（原始文本，含引号）；数组为 null
        public List<JsonNode> Children;
        public string Path;             // 例如 $ / $."address" / $."items"[2]，用来记住折叠状态
    }

    /// <summary>可折叠的一行。</summary>
    public class FoldLine
    {
        public int Line;               // 输出文本中的行号（从 0 开始）
        public JsonNode Node;
        public bool Collapsed;
        public int PlaceholderStart = -1; // 折叠后 "… N 个属性" 的位置，点击可展开
        public int PlaceholderLength;
    }

    public class FoldRenderResult
    {
        public string Text;
        public List<JsonSpan> Spans = new List<JsonSpan>();
        public List<FoldLine> Folds = new List<FoldLine>(); // 按 Line 递增
        public int[] LineStarts;
    }

    /// <summary>把已经校验过的 JSON 文本解析成节点树。</summary>
    public static class JsonDom
    {
        public static JsonNode Parse(string s)
        {
            int pos = 0;
            if (s.Length > 0 && s[0] == '﻿') pos = 1;
            return ParseValue(s, ref pos, "$");
        }

        private static void SkipWs(string s, ref int pos)
        {
            while (pos < s.Length && (s[pos] == ' ' || s[pos] == '\t' || s[pos] == '\r' || s[pos] == '\n')) pos++;
        }

        private static JsonNode ParseValue(string s, ref int pos, string path)
        {
            SkipWs(s, ref pos);
            char c = s[pos];
            var node = new JsonNode { Path = path };

            if (c == '{' || c == '[')
            {
                bool isArray = c == '[';
                char close = isArray ? ']' : '}';
                node.IsContainer = true;
                node.IsArray = isArray;
                node.Children = new List<JsonNode>();
                if (!isArray) node.Keys = new List<string>();
                pos++;
                SkipWs(s, ref pos);
                if (s[pos] == close) { pos++; return node; }
                while (true)
                {
                    string childPath;
                    if (isArray)
                    {
                        childPath = path + "[" + node.Children.Count + "]";
                    }
                    else
                    {
                        SkipWs(s, ref pos);
                        string key = ReadString(s, ref pos);
                        node.Keys.Add(key);
                        childPath = path + "." + key;
                        SkipWs(s, ref pos);
                        pos++; // :
                    }
                    node.Children.Add(ParseValue(s, ref pos, childPath));
                    SkipWs(s, ref pos);
                    if (s[pos] == ',') { pos++; continue; }
                    pos++; // close
                    return node;
                }
            }

            if (c == '"')
            {
                node.Raw = ReadString(s, ref pos);
                node.Kind = JsonTokenKind.String;
                return node;
            }

            int start = pos;
            while (pos < s.Length && ",]} \t\r\n".IndexOf(s[pos]) < 0) pos++;
            node.Raw = s.Substring(start, pos - start);
            node.Kind = (c == 't' || c == 'f' || c == 'n') ? JsonTokenKind.Literal : JsonTokenKind.Number;
            return node;
        }

        private static string ReadString(string s, ref int pos)
        {
            int start = pos;
            pos++;
            while (s[pos] != '"')
            {
                if (s[pos] == '\\') pos++;
                pos++;
            }
            pos++;
            return s.Substring(start, pos - start);
        }

        /// <summary>收集所有非空容器的路径（可选跳过根节点）。</summary>
        public static void CollectContainerPaths(JsonNode node, HashSet<string> set, bool includeSelf)
        {
            if (!node.IsContainer || node.Children.Count == 0) return;
            if (includeSelf) set.Add(node.Path);
            foreach (JsonNode child in node.Children) CollectContainerPaths(child, set, true);
        }
    }

    /// <summary>按折叠状态输出带缩进的文本，同时记录着色区间和可折叠行。</summary>
    public class JsonFoldRenderer
    {
        private readonly string _indent;
        private readonly HashSet<string> _collapsed;
        private readonly StringBuilder _sb = new StringBuilder();
        private readonly FoldRenderResult _result = new FoldRenderResult();
        private readonly List<int> _lineStarts = new List<int>();

        private JsonFoldRenderer(string indent, HashSet<string> collapsed)
        {
            _indent = indent;
            _collapsed = collapsed;
            _lineStarts.Add(0);
        }

        public static FoldRenderResult Render(JsonNode root, string indent, HashSet<string> collapsed)
        {
            var r = new JsonFoldRenderer(indent, collapsed);
            r.WriteValue(root, 0);
            r._result.Text = r._sb.ToString();
            r._result.LineStarts = r._lineStarts.ToArray();
            return r._result;
        }

        private void Emit(string text, JsonTokenKind kind)
        {
            _result.Spans.Add(new JsonSpan(_sb.Length, text.Length, kind));
            _sb.Append(text);
        }

        private void NewLine(int depth)
        {
            _sb.Append('\n');
            _lineStarts.Add(_sb.Length);
            for (int i = 0; i < depth; i++) _sb.Append(_indent);
        }

        private void WriteValue(JsonNode node, int depth)
        {
            if (!node.IsContainer)
            {
                Emit(node.Raw, node.Kind);
                return;
            }

            string open = node.IsArray ? "[" : "{";
            string close = node.IsArray ? "]" : "}";
            if (node.Children.Count == 0)
            {
                Emit(open + close, JsonTokenKind.Punct);
                return;
            }

            var fold = new FoldLine { Line = _lineStarts.Count - 1, Node = node, Collapsed = _collapsed.Contains(node.Path) };
            _result.Folds.Add(fold);

            Emit(open, JsonTokenKind.Punct);
            if (fold.Collapsed)
            {
                string text = " … " + node.Children.Count + (node.IsArray ? " 个元素 " : " 个属性 ");
                fold.PlaceholderStart = _sb.Length;
                fold.PlaceholderLength = text.Length;
                Emit(text, JsonTokenKind.Comment);
                Emit(close, JsonTokenKind.Punct);
                return;
            }

            for (int i = 0; i < node.Children.Count; i++)
            {
                NewLine(depth + 1);
                if (!node.IsArray)
                {
                    Emit(node.Keys[i], JsonTokenKind.Key);
                    Emit(": ", JsonTokenKind.Punct);
                }
                WriteValue(node.Children[i], depth + 1);
                if (i < node.Children.Count - 1) Emit(",", JsonTokenKind.Punct);
            }
            NewLine(depth);
            Emit(close, JsonTokenKind.Punct);
        }
    }

    /// <summary>双缓冲的面板，用来画折叠按钮。</summary>
    public class FoldGutter : Control
    {
        public FoldGutter()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }
    }
}
