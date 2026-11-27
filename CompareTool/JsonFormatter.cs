using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace CompareTool
{
    public enum JsonTokenKind
    {
        Punct,   // { } [ ] : ,
        Key,
        String,
        Number,
        Literal, // true false null
        Comment  // 折叠后的占位文字 "… N 个属性"
    }

    public struct JsonSpan
    {
        public int Start;
        public int Length;
        public JsonTokenKind Kind;

        public JsonSpan(int start, int length, JsonTokenKind kind)
        {
            Start = start;
            Length = length;
            Kind = kind;
        }
    }

    public class JsonFormatException : Exception
    {
        public int Position { get; private set; }
        public int Line { get; private set; }
        public int Column { get; private set; }

        public JsonFormatException(string message, string input, int position)
            : base(message)
        {
            Position = Math.Max(0, Math.Min(position, input.Length));
            int line = 1, col = 1;
            for (int i = 0; i < Position; i++)
            {
                if (input[i] == '\n') { line++; col = 1; }
                else col++;
            }
            Line = line;
            Column = col;
        }
    }

    public class JsonFormatResult
    {
        public string Text;
        public List<JsonSpan> Spans;
        public int UnwrapCount; // 去除了几层"被转义成字符串的 JSON"
    }

    /// <summary>
    /// 严格的 JSON 校验 + 格式化。数字、字符串保持原样输出（不会丢精度、不会改转义），键顺序不变。
    /// </summary>
    public class JsonFormatter
    {
        private const int MaxDepth = 512;

        private readonly string _s;
        private readonly string _indent; // null 表示压缩输出
        private readonly StringBuilder _out = new StringBuilder();
        private readonly List<JsonSpan> _spans = new List<JsonSpan>();
        private int _pos;

        private JsonFormatter(string input, string indent)
        {
            _s = input;
            _indent = indent;
        }

        /// <param name="indent">缩进字符串，例如 "  "、"    "、"\t"；null 表示压缩成一行。</param>
        /// <param name="unwrapStrings">顶层是字符串且内容本身是 JSON 时，自动去转义后再格式化。</param>
        public static JsonFormatResult Format(string input, string indent, bool unwrapStrings)
        {
            var result = Run(input, indent);
            if (!unwrapStrings) return result;

            for (int i = 0; i < 5; i++)
            {
                string trimmed = result.Text.Trim();
                if (!(trimmed.Length >= 2 && trimmed[0] == '"')) break;
                string inner = DecodeStringLiteral(trimmed).Trim();
                if (inner.Length == 0 || (inner[0] != '{' && inner[0] != '[')) break;
                JsonFormatResult innerResult;
                try { innerResult = Run(inner, indent); }
                catch (JsonFormatException) { break; }
                innerResult.UnwrapCount = result.UnwrapCount + 1;
                result = innerResult;
            }
            return result;
        }

        private static JsonFormatResult Run(string input, string indent)
        {
            var f = new JsonFormatter(input, indent);
            if (f._s.Length > 0 && f._s[0] == '\uFEFF') f._pos = 1;
            f.SkipWs();
            if (f._pos >= f._s.Length) throw f.Error("内容为空");
            f.ParseValue(0);
            f.SkipWs();
            if (f._pos < f._s.Length) throw f.Error("JSON 已结束，但后面还有多余内容");

            var r = new JsonFormatResult();
            r.Text = f._out.ToString();
            r.Spans = f._spans;
            return r;
        }

        // ------------------------------------------------------------------ 解析

        private JsonFormatException Error(string message)
        {
            return new JsonFormatException(message, _s, _pos);
        }

        private void SkipWs()
        {
            while (_pos < _s.Length)
            {
                char c = _s[_pos];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n') _pos++;
                else break;
            }
        }

        private void ParseValue(int depth)
        {
            if (depth > MaxDepth) throw Error("嵌套层级过深");
            SkipWs();
            if (_pos >= _s.Length) throw Error("意外结束，缺少值");

            char c = _s[_pos];
            switch (c)
            {
                case '{': ParseObject(depth); break;
                case '[': ParseArray(depth); break;
                case '"': Emit(ReadString(), JsonTokenKind.String); break;
                case 't': ReadLiteral("true"); break;
                case 'f': ReadLiteral("false"); break;
                case 'n': ReadLiteral("null"); break;
                default:
                    if (c == '-' || (c >= '0' && c <= '9')) Emit(ReadNumber(), JsonTokenKind.Number);
                    else if (char.IsLetter(c))
                        throw Error("无法识别的值（true / false / null 必须小写，字符串需要用双引号括起来）");
                    else if (c == '\'')
                        throw Error("JSON 字符串必须用双引号，不能用单引号");
                    else throw Error("无法识别的字符 '" + Printable(c) + "'，这里应该是一个值");
                    break;
            }
        }

        private void ParseObject(int depth)
        {
            _pos++; // {
            Emit("{", JsonTokenKind.Punct);
            SkipWs();
            if (_pos < _s.Length && _s[_pos] == '}')
            {
                _pos++;
                Emit("}", JsonTokenKind.Punct);
                return;
            }

            while (true)
            {
                NewLine(depth + 1);
                SkipWs();
                if (_pos >= _s.Length) throw Error("意外结束，对象缺少 '}'");
                if (_s[_pos] != '"')
                {
                    if (_s[_pos] == '}') throw Error("'}' 前面多了一个逗号");
                    throw Error("这里应该是用双引号括起来的键名");
                }
                Emit(ReadString(), JsonTokenKind.Key);

                SkipWs();
                if (_pos >= _s.Length || _s[_pos] != ':') throw Error("键名后面缺少 ':'");
                _pos++;
                Emit(_indent == null ? ":" : ": ", JsonTokenKind.Punct);

                ParseValue(depth + 1);

                SkipWs();
                if (_pos >= _s.Length) throw Error("意外结束，对象缺少 '}'");
                char c = _s[_pos];
                if (c == ',')
                {
                    _pos++;
                    Emit(",", JsonTokenKind.Punct);
                    continue;
                }
                if (c == '}')
                {
                    _pos++;
                    NewLine(depth);
                    Emit("}", JsonTokenKind.Punct);
                    return;
                }
                throw Error("这里应该是 ',' 或 '}'");
            }
        }

        private void ParseArray(int depth)
        {
            _pos++; // [
            Emit("[", JsonTokenKind.Punct);
            SkipWs();
            if (_pos < _s.Length && _s[_pos] == ']')
            {
                _pos++;
                Emit("]", JsonTokenKind.Punct);
                return;
            }

            while (true)
            {
                NewLine(depth + 1);
                SkipWs();
                if (_pos < _s.Length && _s[_pos] == ']') throw Error("']' 前面多了一个逗号");
                ParseValue(depth + 1);

                SkipWs();
                if (_pos >= _s.Length) throw Error("意外结束，数组缺少 ']'");
                char c = _s[_pos];
                if (c == ',')
                {
                    _pos++;
                    Emit(",", JsonTokenKind.Punct);
                    continue;
                }
                if (c == ']')
                {
                    _pos++;
                    NewLine(depth);
                    Emit("]", JsonTokenKind.Punct);
                    return;
                }
                throw Error("这里应该是 ',' 或 ']'");
            }
        }

        private string ReadString()
        {
            int start = _pos;
            _pos++; // opening quote
            while (true)
            {
                if (_pos >= _s.Length)
                {
                    _pos = start;
                    throw Error("字符串没有结束的双引号");
                }
                char c = _s[_pos];
                if (c == '"') { _pos++; break; }
                if (c == '\\')
                {
                    if (_pos + 1 >= _s.Length) { _pos++; throw Error("字符串中的转义不完整"); }
                    char e = _s[_pos + 1];
                    if (e == 'u')
                    {
                        for (int i = 2; i <= 5; i++)
                        {
                            if (_pos + i >= _s.Length || !IsHex(_s[_pos + i]))
                            {
                                throw Error("\\u 后面需要 4 位十六进制数字");
                            }
                        }
                        _pos += 6;
                        continue;
                    }
                    if ("\"\\/bfnrt".IndexOf(e) < 0) throw Error("无效的转义字符 '\\" + Printable(e) + "'");
                    _pos += 2;
                    continue;
                }
                if (c < 0x20)
                {
                    throw Error("字符串中不能直接包含控制字符（例如换行），需要写成 \\n 这样的转义");
                }
                _pos++;
            }
            return _s.Substring(start, _pos - start);
        }

        private string ReadNumber()
        {
            int start = _pos;
            if (_s[_pos] == '-') _pos++;
            if (_pos >= _s.Length || !IsDigit(_s[_pos])) throw Error("数字格式不正确");
            if (_s[_pos] == '0')
            {
                _pos++;
                if (_pos < _s.Length && IsDigit(_s[_pos])) throw Error("数字不能以 0 开头");
            }
            else
            {
                while (_pos < _s.Length && IsDigit(_s[_pos])) _pos++;
            }
            if (_pos < _s.Length && _s[_pos] == '.')
            {
                _pos++;
                if (_pos >= _s.Length || !IsDigit(_s[_pos])) throw Error("小数点后面需要数字");
                while (_pos < _s.Length && IsDigit(_s[_pos])) _pos++;
            }
            if (_pos < _s.Length && (_s[_pos] == 'e' || _s[_pos] == 'E'))
            {
                _pos++;
                if (_pos < _s.Length && (_s[_pos] == '+' || _s[_pos] == '-')) _pos++;
                if (_pos >= _s.Length || !IsDigit(_s[_pos])) throw Error("指数部分需要数字");
                while (_pos < _s.Length && IsDigit(_s[_pos])) _pos++;
            }
            return _s.Substring(start, _pos - start);
        }

        private void ReadLiteral(string word)
        {
            if (string.CompareOrdinal(_s, _pos, word, 0, word.Length) != 0)
            {
                throw Error("无法识别的值，是不是想写 " + word + "？（注意 JSON 区分大小写，字符串需要双引号）");
            }
            _pos += word.Length;
            Emit(word, JsonTokenKind.Literal);
        }

        // ------------------------------------------------------------------ 输出

        private void Emit(string text, JsonTokenKind kind)
        {
            _spans.Add(new JsonSpan(_out.Length, text.Length, kind));
            _out.Append(text);
        }

        private void NewLine(int depth)
        {
            if (_indent == null) return;
            _out.Append('\n');
            for (int i = 0; i < depth; i++) _out.Append(_indent);
        }

        // ------------------------------------------------------------------ 工具

        private static bool IsDigit(char c) { return c >= '0' && c <= '9'; }

        private static bool IsHex(char c)
        {
            return (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
        }

        private static string Printable(char c)
        {
            if (c < 0x20) return "\\x" + ((int)c).ToString("X2");
            return c.ToString();
        }

        /// <summary>把 JSON 字符串字面量（含两端引号）解码成实际字符串。</summary>
        public static string DecodeStringLiteral(string literal)
        {
            var sb = new StringBuilder(literal.Length);
            for (int i = 1; i < literal.Length - 1; i++)
            {
                char c = literal[i];
                if (c != '\\') { sb.Append(c); continue; }
                char e = literal[++i];
                switch (e)
                {
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        sb.Append((char)int.Parse(literal.Substring(i + 1, 4), NumberStyles.HexNumber));
                        i += 4;
                        break;
                    default: sb.Append(e); break; // \" \\ \/
                }
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------------ RTF（带语法着色）

        /// <summary>生成带颜色的 RTF，直接赋值给 RichTextBox.Rtf，比逐段 Select 上色快得多。</summary>
        public static string ToRtf(string text, List<JsonSpan> spans, string fontName, float fontSize)
        {
            // 颜色表：1 标点 2 键 3 字符串 4 数字 5 true/false/null
            var sb = new StringBuilder(text.Length * 2 + 512);
            sb.Append(@"{\rtf1\ansi\ansicpg936\deff0{\fonttbl{\f0\fmodern\fcharset0 ");
            sb.Append(fontName);
            sb.Append(@";}}");
            sb.Append(@"{\colortbl ;\red80\green80\blue80;\red0\green84\blue166;\red163\green21\blue21;\red9\green134\blue88;\red0\green0\blue255;\red128\green128\blue128;\red232\green232\blue232;}");
            sb.Append(@"\uc1\pard\f0\fs");
            sb.Append(((int)Math.Round(fontSize * 2)).ToString(CultureInfo.InvariantCulture));
            sb.Append(' ');

            int pos = 0;
            foreach (JsonSpan span in spans)
            {
                if (span.Start > pos) AppendRtfText(sb, text, pos, span.Start - pos); // 换行和缩进
                sb.Append(@"\cf");
                sb.Append(ColorIndex(span.Kind));
                if (span.Kind == JsonTokenKind.Comment) sb.Append(@"\i\highlight7");
                sb.Append(' ');
                AppendRtfText(sb, text, span.Start, span.Length);
                if (span.Kind == JsonTokenKind.Comment) sb.Append(@"\i0\highlight0 ");
                pos = span.Start + span.Length;
            }
            if (pos < text.Length) AppendRtfText(sb, text, pos, text.Length - pos);
            sb.Append('}');
            return sb.ToString();
        }

        private static int ColorIndex(JsonTokenKind kind)
        {
            switch (kind)
            {
                case JsonTokenKind.Key: return 2;
                case JsonTokenKind.String: return 3;
                case JsonTokenKind.Number: return 4;
                case JsonTokenKind.Literal: return 5;
                case JsonTokenKind.Comment: return 6;
                default: return 1;
            }
        }

        private static void AppendRtfText(StringBuilder sb, string text, int start, int length)
        {
            int end = start + length;
            for (int i = start; i < end; i++)
            {
                char c = text[i];
                switch (c)
                {
                    case '\\': sb.Append(@"\\"); break;
                    case '{': sb.Append(@"\{"); break;
                    case '}': sb.Append(@"\}"); break;
                    case '\n': sb.Append("\\par\r\n"); break;
                    case '\t': sb.Append(@"\tab "); break;
                    default:
                        if (c < 0x80) sb.Append(c);
                        else
                        {
                            sb.Append(@"\u");
                            sb.Append(((int)(short)c).ToString(CultureInfo.InvariantCulture));
                            sb.Append('?');
                        }
                        break;
                }
            }
        }
    }
}
