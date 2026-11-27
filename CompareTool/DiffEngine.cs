using System;
using System.Collections.Generic;
using System.Text;

namespace CompareTool
{
    public enum DiffKind
    {
        Equal,
        Delete, // only in left (A)
        Insert  // only in right (B)
    }

    public struct DiffOp
    {
        public DiffKind Kind;
        public int AIndex; // index into A (valid for Equal / Delete)
        public int BIndex; // index into B (valid for Equal / Insert)

        public DiffOp(DiffKind kind, int aIndex, int bIndex)
        {
            Kind = kind;
            AIndex = aIndex;
            BIndex = bIndex;
        }
    }

    /// <summary>
    /// A contiguous region of difference: LeftCount lines starting at LeftStart were
    /// replaced by RightCount lines starting at RightStart.
    /// </summary>
    public class DiffBlock
    {
        public int LeftStart;
        public int LeftCount;
        public int RightStart;
        public int RightCount;
    }

    /// <summary>
    /// Myers O(ND) difference algorithm over integer sequences.
    /// </summary>
    public static class DiffEngine
    {
        public static List<DiffOp> Diff(int[] a, int[] b)
        {
            var result = new List<DiffOp>();

            // Trim common prefix / suffix to keep the core problem small.
            int prefix = 0;
            while (prefix < a.Length && prefix < b.Length && a[prefix] == b[prefix]) prefix++;

            int suffix = 0;
            while (suffix < a.Length - prefix && suffix < b.Length - prefix &&
                   a[a.Length - 1 - suffix] == b[b.Length - 1 - suffix]) suffix++;

            for (int i = 0; i < prefix; i++) result.Add(new DiffOp(DiffKind.Equal, i, i));

            int n = a.Length - prefix - suffix;
            int m = b.Length - prefix - suffix;
            if (n > 0 || m > 0)
            {
                result.AddRange(MyersCore(a, prefix, n, b, prefix, m));
            }

            for (int i = 0; i < suffix; i++)
            {
                result.Add(new DiffOp(DiffKind.Equal, a.Length - suffix + i, b.Length - suffix + i));
            }
            return result;
        }

        private static List<DiffOp> MyersCore(int[] a, int aOff, int n, int[] b, int bOff, int m)
        {
            var ops = new List<DiffOp>();
            if (n == 0)
            {
                for (int j = 0; j < m; j++) ops.Add(new DiffOp(DiffKind.Insert, -1, bOff + j));
                return ops;
            }
            if (m == 0)
            {
                for (int i = 0; i < n; i++) ops.Add(new DiffOp(DiffKind.Delete, aOff + i, -1));
                return ops;
            }

            int max = n + m;
            int offset = max;
            int[] v = new int[2 * max + 2];
            var trace = new List<int[]>();
            int finalD = -1;

            for (int d = 0; d <= max; d++)
            {
                trace.Add((int[])v.Clone());
                for (int k = -d; k <= d; k += 2)
                {
                    int x;
                    if (k == -d || (k != d && v[offset + k - 1] < v[offset + k + 1]))
                        x = v[offset + k + 1];
                    else
                        x = v[offset + k - 1] + 1;
                    int y = x - k;
                    while (x < n && y < m && a[aOff + x] == b[bOff + y]) { x++; y++; }
                    v[offset + k] = x;
                    if (x >= n && y >= m)
                    {
                        finalD = d;
                        break;
                    }
                }
                if (finalD >= 0) break;
            }

            // Backtrack
            int cx = n, cy = m;
            for (int d = finalD; d > 0; d--)
            {
                int[] pv = trace[d];
                int k = cx - cy;
                int prevK;
                if (k == -d || (k != d && pv[offset + k - 1] < pv[offset + k + 1]))
                    prevK = k + 1;
                else
                    prevK = k - 1;
                int prevX = pv[offset + prevK];
                int prevY = prevX - prevK;

                while (cx > prevX && cy > prevY)
                {
                    cx--; cy--;
                    ops.Add(new DiffOp(DiffKind.Equal, aOff + cx, bOff + cy));
                }
                if (prevK == k + 1)
                    ops.Add(new DiffOp(DiffKind.Insert, -1, bOff + prevY));
                else
                    ops.Add(new DiffOp(DiffKind.Delete, aOff + prevX, -1));
                cx = prevX;
                cy = prevY;
            }
            while (cx > 0 && cy > 0)
            {
                cx--; cy--;
                ops.Add(new DiffOp(DiffKind.Equal, aOff + cx, bOff + cy));
            }

            ops.Reverse();
            return ops;
        }

        /// <summary>
        /// Group an edit script into blocks of changes.
        /// </summary>
        public static List<DiffBlock> ToBlocks(List<DiffOp> ops)
        {
            var blocks = new List<DiffBlock>();
            int aPos = 0, bPos = 0;
            DiffBlock current = null;

            foreach (DiffOp op in ops)
            {
                if (op.Kind == DiffKind.Equal)
                {
                    if (current != null) { blocks.Add(current); current = null; }
                    aPos = op.AIndex + 1;
                    bPos = op.BIndex + 1;
                }
                else
                {
                    if (current == null)
                    {
                        current = new DiffBlock();
                        current.LeftStart = aPos;
                        current.RightStart = bPos;
                    }
                    if (op.Kind == DiffKind.Delete) { current.LeftCount++; aPos = op.AIndex + 1; }
                    else { current.RightCount++; bPos = op.BIndex + 1; }
                }
            }
            if (current != null) blocks.Add(current);
            return blocks;
        }

        /// <summary>
        /// Maps each line to an integer id so lines can be compared quickly.
        /// </summary>
        public static void LinesToIds(string[] left, string[] right, bool ignoreCase, bool ignoreWhitespace,
                                      out int[] leftIds, out int[] rightIds)
        {
            var map = new Dictionary<string, int>(StringComparer.Ordinal);
            leftIds = new int[left.Length];
            rightIds = new int[right.Length];
            for (int i = 0; i < left.Length; i++) leftIds[i] = GetId(map, Normalize(left[i], ignoreCase, ignoreWhitespace));
            for (int i = 0; i < right.Length; i++) rightIds[i] = GetId(map, Normalize(right[i], ignoreCase, ignoreWhitespace));
        }

        private static int GetId(Dictionary<string, int> map, string key)
        {
            int id;
            if (!map.TryGetValue(key, out id))
            {
                id = map.Count;
                map.Add(key, id);
            }
            return id;
        }

        private static string Normalize(string s, bool ignoreCase, bool ignoreWhitespace)
        {
            if (ignoreWhitespace)
            {
                var sb = new StringBuilder(s.Length);
                foreach (char c in s) if (!char.IsWhiteSpace(c)) sb.Append(c);
                s = sb.ToString();
            }
            if (ignoreCase) s = s.ToLowerInvariant();
            return s;
        }

        /// <summary>
        /// Character-level diff of two lines. Returns the character positions (in each line)
        /// that differ.
        /// </summary>
        public static void CharDiff(string left, string right, bool ignoreCase, bool ignoreWhitespace,
                                    List<int> leftChanged, List<int> rightChanged)
        {
            List<int> li = SignificantIndexes(left, ignoreWhitespace);
            List<int> ri = SignificantIndexes(right, ignoreWhitespace);

            int[] a = new int[li.Count];
            int[] b = new int[ri.Count];
            for (int i = 0; i < li.Count; i++) a[i] = CharKey(left[li[i]], ignoreCase);
            for (int i = 0; i < ri.Count; i++) b[i] = CharKey(right[ri[i]], ignoreCase);

            foreach (DiffOp op in Diff(a, b))
            {
                if (op.Kind == DiffKind.Delete) leftChanged.Add(li[op.AIndex]);
                else if (op.Kind == DiffKind.Insert) rightChanged.Add(ri[op.BIndex]);
            }
        }

        private static List<int> SignificantIndexes(string s, bool ignoreWhitespace)
        {
            var list = new List<int>(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                if (ignoreWhitespace && char.IsWhiteSpace(s[i])) continue;
                list.Add(i);
            }
            return list;
        }

        private static int CharKey(char c, bool ignoreCase)
        {
            return ignoreCase ? char.ToLowerInvariant(c) : c;
        }
    }
}
