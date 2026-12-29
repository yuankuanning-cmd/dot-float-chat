using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace DotFloatChat
{
    internal sealed class CompletionReceipt
    {
        public string Receipt;
        public bool IsGitCommit;
        public string TaskKey;
        public string ContextText;

        // Never treat the prefix of a still-streaming or malformed line as
        // an anonymous receipt. The two shorter forms are for legacy jobs.
        private static readonly Regex PushLine = new Regex(
            @"^PUSHED\s*[:：]\s*(?<hash>[0-9a-f]{7,40})(?:\s*[|｜]\s*[0-9]+(?:\s*(?:个文件|文件|files?))?(?:\s*[|｜]\s*(?<key>[a-z0-9_.-]{1,128}))?)?\s*[。.]?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Partial = new Regex(
            @"\bPARTIAL_PUSH\s*[:：]|子项|子任务|子闭环|分项推送|阶段性推送|继续做剩余|本条未完|暂未全部完工|部分推送|仅推送部分|已推送部分|未销账|不销账|未闭环|未全部完成|整项未完|只报进度",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Decoration = new Regex(@"^(?:[-*+•]\s+|\d+[.)、]\s+|[✅✔]\s*)");

        // Never turn a partial report into a completion, even when the same
        // reply contains a stray PUSHED line. Disambiguate mixed batches by ID.
        internal static bool ProgressOnly(string text, string key, List<InFlightTask> active)
        {
            if (String.IsNullOrEmpty(text) || !Partial.IsMatch(text)) return false;
            foreach (string part in Regex.Split(text, @"[\r\n。；;！？]"))
            {
                if (!Partial.IsMatch(part)) continue;
                if (String.IsNullOrEmpty(key) || Mentions(part, key)) return true;
                if (active != null && active.Exists(t => Mentions(part, t.TaskKey))) continue;
                if (Regex.IsMatch(part, @"PARTIAL_PUSH\s*[:：].+[|｜]\s*[A-Za-z0-9_.-]+\s*$", RegexOptions.IgnoreCase)) continue;
                // A progress-only qualifier without an ID cannot be safely attributed.
                return true;
            }
            return false;
        }

        public static List<CompletionReceipt> Extract(string text, bool requireGit, bool parallel,
            List<InFlightTask> active = null)
        {
            var results = new List<CompletionReceipt>();
            if (string.IsNullOrWhiteSpace(text)) return results;
            var lines = new List<string>();
            bool fenced = false;
            foreach (string raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                string line = raw.Trim();
                if (line.StartsWith("\x60\x60\x60") || line.StartsWith("~~~")) { fenced = !fenced; continue; }
                if (fenced || line.StartsWith(">")) continue;
                if (line.Length != 0) lines.Add(line);
            }
            int tail = Math.Max(0, lines.Count - 4);
            bool partial = !parallel && lines.GetRange(tail, lines.Count - tail).Exists(Partial.IsMatch);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int previous = -1;
            for (int i = 0; i < lines.Count; i++)
            {
                string line = Decoration.Replace(lines[i], "").Replace("**", "").Replace("\u200b", "")
                    .Replace("\uFEFF", "").Replace("\x60", "").Trim();
                if ((partial && i >= tail) || !line.StartsWith("PUSHED", StringComparison.OrdinalIgnoreCase)) continue;
                // Markdown may collapse a soft newline separating two receipts.
                foreach (string chunk in Regex.Split(line, @"\s+(?=PUSHED\s*[:：])", RegexOptions.IgnoreCase))
                {
                    Match m = PushLine.Match(chunk);
                    if (!m.Success) continue;
                    string hash = m.Groups["hash"].Value;
                    string key = m.Groups["key"].Value.TrimEnd('.');
                    if (hash == "1234567" || hash.Trim('0').Length == 0 ||
                        string.Equals(hash, "abcdef0", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(key, "TASK_ID", StringComparison.OrdinalIgnoreCase) ||
                        (m.Groups["key"].Success && key.Length == 0)) continue;
                    if (ProgressOnly(text, key, active)) continue;
                    if (!seen.Add(hash + "|" + key)) continue;
                    int start = Math.Min(i, Math.Max(previous + 1, i - 2));
                    string context = string.Join("\n", lines.GetRange(start, i + 1 - start).ToArray());
                    previous = i;
                    results.Add(new CompletionReceipt { Receipt = hash, IsGitCommit = true,
                        TaskKey = key, ContextText = context });
                }
            }
            if (results.Count == 0 && !requireGit && !partial && !Partial.IsMatch(text))
            {
                for (int i = lines.Count - 1; i >= tail; --i)
                {
                    Match m = Regex.Match(lines[i].Trim('\x60', '*', '_', ' '), @"^DONE\s*[:：]\s*(.+)$", RegexOptions.IgnoreCase);
                    if (!m.Success) continue;
                    string summary = m.Groups[1].Value.Trim();
                    if (summary.Length < 2 || summary.Contains("<一句话")) continue;
                    results.Add(new CompletionReceipt { Receipt = "DONE:" + summary.Substring(0, Math.Min(summary.Length, 24)),
                        TaskKey = "", ContextText = text });
                    break;
                }
            }
            return results;
        }

        public static bool Mentions(string text, string key)
        {
            return !string.IsNullOrWhiteSpace(key) && Regex.IsMatch(text ?? "",
                @"(?<![A-Za-z0-9_.-])" + Regex.Escape(key) + @"(?![A-Za-z0-9_.-])",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
    }

    // Prose is a hint to ask for a receipt, never authority to close a slot.
    internal sealed class ReceiptReview
    {
        private readonly HashSet<string> pending = new HashSet<string>();
        private readonly HashSet<string> requested = new HashSet<string>();
        private readonly List<string> sending = new List<string>();
        private DateTime due = DateTime.MaxValue;
        private static readonly Regex Report = new Regex(
            @"已(?:经)?(?:全部|分别|成功)?(?:验收|完成|提交|合入|推送)|完成并推送|均已推|已推到|已推至|已推送|PUSHED\s*[:：]",
            RegexOptions.IgnoreCase);
        private static readonly Regex Unfinished = new Regex(@"未完成|未验收|未推|未销账|还没|仍待|部分|子闭环|暂不|待验|示例");

        public void Observe(string text, List<InFlightTask> active, DateTime now, bool unassigned = false)
        {
            if (active.Count == 0) return;
            var partial = new HashSet<string>();
            foreach (var task in active)
                if (CompletionReceipt.ProgressOnly(text, task.TaskKey, active))
                {
                    partial.Add(task.Id);
                    if (CompletionReceipt.Mentions(text, task.TaskKey)) pending.Remove(task.Id);
                }
            if (!Report.IsMatch(text)) return;
            foreach (string part in Regex.Split(text, @"[。\n；;！？]"))
            {
                if (!Report.IsMatch(part) || Unfinished.IsMatch(part)) continue;
                foreach (var task in active)
                {
                    if (task.Legacy || requested.Contains(task.Id) || partial.Contains(task.Id)) continue;
                    if (!unassigned && !CompletionReceipt.Mentions(part, task.TaskKey)) continue;
                    if (pending.Add(task.Id) && pending.Count == 1) due = now.AddSeconds(30);
                }
            }
        }

        public string DueKeys(List<InFlightTask> active, DateTime now)
        {
            if (now < due) return "";
            sending.Clear();
            var keys = new List<string>();
            foreach (var task in active)
            {
                if (!pending.Contains(task.Id)) continue;
                sending.Add(task.Id);
                keys.Add(task.TaskKey);
            }
            if (keys.Count == 0) { pending.Clear(); due = DateTime.MaxValue; }
            return string.Join(", ", keys.ToArray());
        }

        public void Sent()
        {
            foreach (string id in sending) { pending.Remove(id); requested.Add(id); }
            sending.Clear();
            if (pending.Count == 0) due = DateTime.MaxValue;
        }
    }
}
