using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace DotFloatChat
{
    internal sealed class QueuedMessage
    {
        public string Id { get; set; }
        public string Text { get; set; }
        public long CreatedUtcTicks { get; set; }
        public string TaskKey { get; set; }
        public List<string> DependsOn { get; set; }
        public string Lane { get; set; }
        public string WriteScope { get; set; }
        public bool Exclusive { get; set; }
        public List<string> MatchKeywords { get; set; }

        public QueuedMessage()
        {
            Id = Guid.NewGuid().ToString("N");
            Text = "";
            CreatedUtcTicks = DateTime.UtcNow.Ticks;
            TaskKey = "";
            DependsOn = new List<string>();
            Lane = "";
            WriteScope = "";
            Exclusive = false;
            MatchKeywords = new List<string>();
        }

        public QueuedMessage(string text)
        {
            Id = Guid.NewGuid().ToString("N");
            Text = text ?? "";
            CreatedUtcTicks = DateTime.UtcNow.Ticks;
            TaskKey = "";
            DependsOn = new List<string>();
            Lane = "";
            WriteScope = "";
            Exclusive = false;
            MatchKeywords = new List<string>();
        }
    }

    internal sealed class InFlightTask
    {
        public string Id { get; set; }
        public string TaskKey { get; set; }
        public string Title { get; set; }
        public string Lane { get; set; }
        public string WriteScope { get; set; }
        public bool Exclusive { get; set; }
        public bool Legacy { get; set; }
        public long SentUtcTicks { get; set; }
        public List<string> MatchKeywords { get; set; }

        public InFlightTask()
        {
            Id = "";
            TaskKey = "";
            Title = "";
            Lane = "";
            WriteScope = "";
            Exclusive = false;
            Legacy = false;
            SentUtcTicks = DateTime.UtcNow.Ticks;
            MatchKeywords = new List<string>();
        }
    }

    internal sealed class SentHistoryEntry
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string Text { get; set; }
        public string SentLocalTime { get; set; }
        public long SentUtcTicks { get; set; }
        public int DurationSeconds { get; set; }
        public string PushedCommit { get; set; }
        public string Status { get; set; }

        public SentHistoryEntry()
        {
            Id = "";
            Title = "";
            Text = "";
            SentLocalTime = "";
            PushedCommit = "";
            Status = "sent";
        }
    }

    internal sealed class MessageQueueData
    {
        public string SendMode { get; set; } // "smart" (idle auto-send) or "interval" (fixed minutes)
        public int IntervalMinutes { get; set; }
        public int IdleBufferSeconds { get; set; }
        public bool IsPaused { get; set; }
        public long NextSendUtcTicks { get; set; }
        public int RemainingSecondsWhenPaused { get; set; }
        public int MaxParallel { get; set; }
        public int MaxRustHeavy { get; set; }
        public List<InFlightTask> InFlight { get; set; }
        public List<string> CompletedTaskKeys { get; set; }
        public List<QueuedMessage> Items { get; set; }

        public MessageQueueData()
        {
            SendMode = "smart";
            IntervalMinutes = 5;
            IdleBufferSeconds = 30;
            IsPaused = false;
            NextSendUtcTicks = 0;
            RemainingSecondsWhenPaused = 0;
            MaxParallel = 1;
            MaxRustHeavy = 1;
            InFlight = new List<InFlightTask>();
            CompletedTaskKeys = new List<string>();
            Items = new List<QueuedMessage>();
        }
    }

    internal sealed class MessageQueueStore
    {
        private readonly MessageQueueData _data;
        private readonly List<SentHistoryEntry> _history;
        private string _lastMirroredSignature = "";

        public event EventHandler Changed;

        public static string QueueFilePath
        {
            get { return Path.Combine(AppConfig.DataDir, "queue.json"); }
        }

        public static string InboxFilePath
        {
            get { return Path.Combine(AppConfig.DataDir, "inbox.json"); }
        }

        public static string HistoryFilePath
        {
            get { return Path.Combine(AppConfig.DataDir, "history.json"); }
        }

        public static string OutboxFilePath
        {
            get { return Path.Combine(AppConfig.DataDir, "outbox.json"); }
        }

        public static string ChatMirrorJsonlPath
        {
            get { return Path.Combine(AppConfig.DataDir, "chat_mirror.jsonl"); }
        }

        public MessageQueueStore()
        {
            _data = LoadFromDisk();
            _history = LoadHistoryFromDisk();
            Sanitize();
        }

        public string SendMode
        {
            get { return _data.SendMode; }
        }

        public bool IsSmartMode
        {
            get { return string.Equals(_data.SendMode, "smart", StringComparison.OrdinalIgnoreCase); }
        }

        public int IntervalMinutes
        {
            get { return _data.IntervalMinutes; }
        }

        public int IdleBufferSeconds
        {
            get { return _data.IdleBufferSeconds; }
        }

        public bool IsPaused
        {
            get { return _data.IsPaused; }
        }

        public int Count
        {
            get { return _data.Items.Count; }
        }

        public int MaxParallel
        {
            get { return _data.MaxParallel; }
        }

        public int MaxRustHeavy
        {
            get { return _data.MaxRustHeavy; }
        }

        public bool IsParallelDagMode
        {
            get { return _data.MaxParallel > 1; }
        }

        public int InFlightCount
        {
            get { return _data.InFlight != null ? _data.InFlight.Count : 0; }
        }

        public int CompletedTaskCount
        {
            get { return _data.CompletedTaskKeys != null ? _data.CompletedTaskKeys.Count : 0; }
        }

        public string GetInFlightSummary()
        {
            if (_data.InFlight == null || _data.InFlight.Count == 0) return "";
            List<string> keys = new List<string>(_data.InFlight.Count);
            for (int i = 0; i < _data.InFlight.Count; i++)
            {
                InFlightTask t = _data.InFlight[i];
                if (t == null) continue;
                string lbl = !string.IsNullOrEmpty(t.TaskKey) ? t.TaskKey : (!string.IsNullOrEmpty(t.Title) ? t.Title : t.Id);
                if (lbl.Length > 24) lbl = lbl.Substring(0, 24);
                keys.Add(lbl);
            }
            return string.Join(",", keys.ToArray());
        }

        public List<InFlightTask> GetInFlightSnapshot()
        {
            List<InFlightTask> copy = new List<InFlightTask>();
            if (_data.InFlight == null) return copy;
            for (int i = 0; i < _data.InFlight.Count; i++)
            {
                InFlightTask t = _data.InFlight[i];
                if (t == null) continue;
                copy.Add(new InFlightTask
                {
                    Id = t.Id,
                    TaskKey = t.TaskKey,
                    Title = t.Title,
                    Lane = t.Lane,
                    WriteScope = t.WriteScope,
                    Exclusive = t.Exclusive,
                    Legacy = t.Legacy,
                    SentUtcTicks = t.SentUtcTicks,
                    MatchKeywords = t.MatchKeywords != null ? new List<string>(t.MatchKeywords) : new List<string>()
                });
            }
            return copy;
        }

        public long NextSendUtcTicks
        {
            get { return _data.NextSendUtcTicks; }
        }

        public List<QueuedMessage> GetSnapshot()
        {
            List<QueuedMessage> copy = new List<QueuedMessage>(_data.Items.Count);
            for (int i = 0; i < _data.Items.Count; i++)
            {
                QueuedMessage m = _data.Items[i];
                copy.Add(new QueuedMessage
                {
                    Id = m.Id,
                    Text = m.Text,
                    CreatedUtcTicks = m.CreatedUtcTicks,
                    TaskKey = m.TaskKey ?? "",
                    DependsOn = m.DependsOn != null ? new List<string>(m.DependsOn) : new List<string>(),
                    Lane = m.Lane ?? "",
                    WriteScope = m.WriteScope ?? "",
                    Exclusive = m.Exclusive,
                    MatchKeywords = m.MatchKeywords != null ? new List<string>(m.MatchKeywords) : new List<string>()
                });
            }
            return copy;
        }

        public QueuedMessage PeekFirst()
        {
            if (_data.Items.Count == 0) return null;
            return _data.Items[0];
        }

        public QueuedMessage PickNextReadyMessage(out string holdReason)
        {
            holdReason = "";
            if (_data.Items.Count == 0) return null;
            if (!IsParallelDagMode)
            {
                return _data.Items[0];
            }

            if (_data.InFlight.Count >= _data.MaxParallel)
            {
                holdReason = "并发槽满(" + _data.InFlight.Count + "/" + _data.MaxParallel + ")";
                return null;
            }

            bool hasExclusiveInFlight = false;
            int rustHeavyInFlight = 0;
            HashSet<string> activeScopes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < _data.InFlight.Count; i++)
            {
                InFlightTask t = _data.InFlight[i];
                if (t == null) continue;
                if (t.Exclusive) hasExclusiveInFlight = true;
                if (string.Equals(t.Lane, "rust-core", StringComparison.OrdinalIgnoreCase)) rustHeavyInFlight++;
                if (!string.IsNullOrWhiteSpace(t.WriteScope)) activeScopes.Add(t.WriteScope.Trim());
            }

            if (hasExclusiveInFlight)
            {
                holdReason = "独占门禁运行中";
                return null;
            }

            HashSet<string> completed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < _data.CompletedTaskKeys.Count; i++)
            {
                string k = _data.CompletedTaskKeys[i];
                if (!string.IsNullOrWhiteSpace(k)) completed.Add(k.Trim());
            }

            int blockedByDep = 0;
            int blockedByRust = 0;
            int blockedByScope = 0;
            int blockedByExclusive = 0;

            for (int i = 0; i < _data.Items.Count; i++)
            {
                QueuedMessage m = _data.Items[i];
                if (m == null) continue;

                if (m.Exclusive && _data.InFlight.Count > 0)
                {
                    blockedByExclusive++;
                    continue;
                }

                bool depsOk = true;
                if (m.DependsOn != null && m.DependsOn.Count > 0)
                {
                    for (int d = 0; d < m.DependsOn.Count; d++)
                    {
                        string dep = (m.DependsOn[d] ?? "").Trim();
                        if (dep.Length > 0 && !completed.Contains(dep))
                        {
                            depsOk = false;
                            break;
                        }
                    }
                }
                if (!depsOk)
                {
                    blockedByDep++;
                    continue;
                }

                if (string.Equals(m.Lane, "rust-core", StringComparison.OrdinalIgnoreCase)
                    && rustHeavyInFlight >= _data.MaxRustHeavy)
                {
                    blockedByRust++;
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(m.WriteScope)
                    && activeScopes.Contains(m.WriteScope.Trim()))
                {
                    blockedByScope++;
                    continue;
                }

                return m;
            }

            List<string> reasons = new List<string>();
            if (blockedByDep > 0) reasons.Add("等前置×" + blockedByDep);
            if (blockedByRust > 0) reasons.Add("重Rust锁×" + blockedByRust);
            if (blockedByScope > 0) reasons.Add("写域互斥×" + blockedByScope);
            if (blockedByExclusive > 0) reasons.Add("等清空门禁×" + blockedByExclusive);
            holdReason = reasons.Count > 0 ? string.Join("/", reasons.ToArray()) : "无就绪任务";
            return null;
        }

        public string CompleteInFlightByReceipt(string commitHash, string explicitTaskKey, string replyText)
        {
            if (_data.InFlight == null || _data.InFlight.Count == 0)
            {
                if (!string.IsNullOrWhiteSpace(explicitTaskKey))
                {
                    AddCompletedKeyInternal(explicitTaskKey);
                    SaveAndNotify();
                    return explicitTaskKey.Trim();
                }
                return "";
            }

            int matchIdx = -1;

            // Tier 1: Exact explicit TASK_ID from PUSHED: <hash> | <files> | <TASK_ID>
            if (!string.IsNullOrWhiteSpace(explicitTaskKey))
            {
                string want = explicitTaskKey.Trim();
                for (int i = 0; i < _data.InFlight.Count; i++)
                {
                    if (_data.InFlight[i] != null && string.Equals(_data.InFlight[i].TaskKey, want, StringComparison.OrdinalIgnoreCase))
                    {
                        matchIdx = i;
                        break;
                    }
                }
            }

            // Tier 2: Exact TaskKey mention or MatchKeywords scoring in replyText (critical for legacy in-flight tasks!)
            if (matchIdx < 0 && !string.IsNullOrWhiteSpace(replyText))
            {
                int bestScore = 0;
                int bestIdx = -1;
                bool tied = false;

                for (int i = 0; i < _data.InFlight.Count; i++)
                {
                    InFlightTask t = _data.InFlight[i];
                    if (t == null) continue;
                    int score = 0;

                    if (!string.IsNullOrWhiteSpace(t.TaskKey))
                    {
                        if (Regex.IsMatch(replyText, @"\b" + Regex.Escape(t.TaskKey.Trim()) + @"\b", RegexOptions.IgnoreCase))
                        {
                            score += 10;
                        }
                    }

                    if (t.MatchKeywords != null)
                    {
                        for (int k = 0; k < t.MatchKeywords.Count; k++)
                        {
                            string kw = (t.MatchKeywords[k] ?? "").Trim();
                            if (kw.Length >= 2 && replyText.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                score += 3;
                            }
                        }
                    }

                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestIdx = i;
                        tied = false;
                    }
                    else if (score > 0 && score == bestScore)
                    {
                        tied = true;
                    }
                }

                if (bestScore > 0 && !tied)
                {
                    matchIdx = bestIdx;
                }
            }

            // Tier 3: FIFO fallback — prefer oldest Legacy task first, then oldest InFlight task overall
            if (matchIdx < 0)
            {
                long oldestTicks = long.MaxValue;
                for (int i = 0; i < _data.InFlight.Count; i++)
                {
                    InFlightTask t = _data.InFlight[i];
                    if (t != null && t.Legacy && t.SentUtcTicks < oldestTicks)
                    {
                        oldestTicks = t.SentUtcTicks;
                        matchIdx = i;
                    }
                }
            }
            if (matchIdx < 0)
            {
                long oldestTicks = long.MaxValue;
                for (int i = 0; i < _data.InFlight.Count; i++)
                {
                    InFlightTask t = _data.InFlight[i];
                    if (t != null && t.SentUtcTicks < oldestTicks)
                    {
                        oldestTicks = t.SentUtcTicks;
                        matchIdx = i;
                    }
                }
            }
            if (matchIdx < 0) matchIdx = 0;

            InFlightTask finished = _data.InFlight[matchIdx];
            _data.InFlight.RemoveAt(matchIdx);
            string completedKey = !string.IsNullOrWhiteSpace(finished.TaskKey)
                ? finished.TaskKey.Trim()
                : (!string.IsNullOrWhiteSpace(explicitTaskKey) ? explicitTaskKey.Trim() : finished.Id);

            AddCompletedKeyInternal(completedKey);
            if (!string.IsNullOrWhiteSpace(explicitTaskKey) && !string.Equals(explicitTaskKey.Trim(), completedKey, StringComparison.OrdinalIgnoreCase))
            {
                AddCompletedKeyInternal(explicitTaskKey.Trim());
            }

            // Also update matching history entry if found
            UpdateHistoryByIdOrKey(finished.Id, completedKey, commitHash, "done");
            SaveAndNotify();
            return completedKey;
        }

        private void AddCompletedKeyInternal(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return;
            string clean = key.Trim();
            for (int i = 0; i < _data.CompletedTaskKeys.Count; i++)
            {
                if (string.Equals(_data.CompletedTaskKeys[i], clean, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }
            _data.CompletedTaskKeys.Add(clean);
            if (_data.CompletedTaskKeys.Count > 500)
            {
                _data.CompletedTaskKeys.RemoveRange(0, _data.CompletedTaskKeys.Count - 500);
            }
        }

        private void UpdateHistoryByIdOrKey(string itemId, string taskKey, string pushedCommit, string status)
        {
            if (_history.Count == 0) return;
            SentHistoryEntry target = null;
            for (int i = 0; i < _history.Count; i++)
            {
                SentHistoryEntry h = _history[i];
                if (h == null) continue;
                if (!string.IsNullOrEmpty(itemId) && string.Equals(h.Id, itemId, StringComparison.Ordinal))
                {
                    target = h;
                    break;
                }
            }
            if (target == null && !string.IsNullOrEmpty(taskKey))
            {
                for (int i = 0; i < Math.Min(30, _history.Count); i++)
                {
                    SentHistoryEntry h = _history[i];
                    if (h != null && string.IsNullOrEmpty(h.PushedCommit)
                        && (h.Text ?? "").IndexOf(taskKey, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        target = h;
                        break;
                    }
                }
            }
            if (target == null) target = _history[0];
            bool changed = false;
            if (!string.IsNullOrEmpty(pushedCommit) && !string.Equals(target.PushedCommit, pushedCommit, StringComparison.Ordinal))
            {
                target.PushedCommit = pushedCommit;
                changed = true;
            }
            if (!string.IsNullOrEmpty(status) && !string.Equals(target.Status, status, StringComparison.Ordinal))
            {
                target.Status = status;
                changed = true;
            }
            if (target.SentUtcTicks > 0 && target.DurationSeconds <= 0 && (!string.IsNullOrEmpty(pushedCommit) || status == "done"))
            {
                int dur = (int)Math.Max(1, Math.Round((DateTime.UtcNow - new DateTime(target.SentUtcTicks, DateTimeKind.Utc)).TotalSeconds));
                target.DurationSeconds = dur;
                changed = true;
            }
            if (changed) SaveHistoryToDisk();
        }

        public QueuedMessage GetById(string id)
        {
            int idx = FindIndex(id);
            return idx >= 0 ? _data.Items[idx] : null;
        }

        public QueuedMessage Enqueue(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            string cleaned = text.Trim();
            QueuedMessage item = new QueuedMessage(cleaned);
            bool wasEmpty = _data.Items.Count == 0;
            _data.Items.Add(item);

            if (wasEmpty)
            {
                if (_data.IsPaused)
                {
                    _data.RemainingSecondsWhenPaused = _data.IntervalMinutes * 60;
                    _data.NextSendUtcTicks = 0;
                }
                else if (IsSmartMode)
                {
                    // Brief grace window when first item is queued so user can queue multiple or edit
                    _data.NextSendUtcTicks = DateTime.UtcNow.AddSeconds(3).Ticks;
                }
                else
                {
                    ScheduleNextFromNow();
                }
            }

            SaveAndNotify();
            return item;
        }

        public bool RemoveById(string id)
        {
            int idx = FindIndex(id);
            if (idx < 0) return false;
            _data.Items.RemoveAt(idx);

            if (_data.Items.Count == 0)
            {
                _data.NextSendUtcTicks = 0;
                _data.RemainingSecondsWhenPaused = 0;
            }
            else if (idx == 0 && !_data.IsPaused && _data.NextSendUtcTicks <= 0)
            {
                ScheduleNextFromNow();
            }

            SaveAndNotify();
            return true;
        }

        public bool MarkSent(string id)
        {
            int idx = FindIndex(id);
            if (idx < 0) return false;
            QueuedMessage sentItem = _data.Items[idx];
            _data.Items.RemoveAt(idx);

            if (IsParallelDagMode && sentItem != null)
            {
                string firstLine = (sentItem.Text ?? "").Replace("\r\n", "\n").Split('\n')[0].Trim();
                if (firstLine.Length > 80) firstLine = firstLine.Substring(0, 80) + "...";
                InFlightTask inflight = new InFlightTask
                {
                    Id = sentItem.Id,
                    TaskKey = !string.IsNullOrWhiteSpace(sentItem.TaskKey) ? sentItem.TaskKey.Trim() : sentItem.Id,
                    Title = firstLine,
                    Lane = sentItem.Lane ?? "",
                    WriteScope = sentItem.WriteScope ?? "",
                    Exclusive = sentItem.Exclusive,
                    Legacy = string.IsNullOrWhiteSpace(sentItem.TaskKey),
                    SentUtcTicks = DateTime.UtcNow.Ticks,
                    MatchKeywords = sentItem.MatchKeywords != null ? new List<string>(sentItem.MatchKeywords) : new List<string>()
                };
                // Avoid duplicate TaskKey in InFlight
                for (int i = _data.InFlight.Count - 1; i >= 0; i--)
                {
                    if (_data.InFlight[i] != null && string.Equals(_data.InFlight[i].TaskKey, inflight.TaskKey, StringComparison.OrdinalIgnoreCase))
                    {
                        _data.InFlight.RemoveAt(i);
                    }
                }
                _data.InFlight.Add(inflight);
            }

            if (_data.Items.Count == 0)
            {
                _data.NextSendUtcTicks = 0;
                _data.RemainingSecondsWhenPaused = 0;
            }
            else if (_data.IsPaused)
            {
                _data.RemainingSecondsWhenPaused = _data.IntervalMinutes * 60;
                _data.NextSendUtcTicks = 0;
            }
            else if (IsSmartMode)
            {
                // Fallback timer in smart mode; actual trigger happens as soon as Dot finishes replying.
                ScheduleNextFromNow();
            }
            else
            {
                ScheduleNextFromNow();
            }

            SaveAndNotify();
            return true;
        }

        public bool UpdateText(string id, string newText)
        {
            if (string.IsNullOrWhiteSpace(newText)) return false;
            int idx = FindIndex(id);
            if (idx < 0) return false;
            _data.Items[idx].Text = newText.Trim();
            SaveAndNotify();
            return true;
        }

        public bool MoveUp(string id)
        {
            int idx = FindIndex(id);
            if (idx <= 0) return false;
            QueuedMessage tmp = _data.Items[idx];
            _data.Items[idx] = _data.Items[idx - 1];
            _data.Items[idx - 1] = tmp;
            SaveAndNotify();
            return true;
        }

        public bool MoveDown(string id)
        {
            int idx = FindIndex(id);
            if (idx < 0 || idx >= _data.Items.Count - 1) return false;
            QueuedMessage tmp = _data.Items[idx];
            _data.Items[idx] = _data.Items[idx + 1];
            _data.Items[idx + 1] = tmp;
            SaveAndNotify();
            return true;
        }

        public bool MoveToTop(string id)
        {
            int idx = FindIndex(id);
            if (idx <= 0) return false;
            QueuedMessage item = _data.Items[idx];
            _data.Items.RemoveAt(idx);
            _data.Items.Insert(0, item);
            SaveAndNotify();
            return true;
        }

        public bool MoveItem(int fromIndex, int toIndex)
        {
            if (fromIndex < 0 || fromIndex >= _data.Items.Count) return false;
            if (toIndex < 0) toIndex = 0;
            if (toIndex >= _data.Items.Count) toIndex = _data.Items.Count - 1;
            if (fromIndex == toIndex) return false;
            QueuedMessage item = _data.Items[fromIndex];
            _data.Items.RemoveAt(fromIndex);
            _data.Items.Insert(toIndex, item);
            SaveAndNotify();
            return true;
        }

        public List<SentHistoryEntry> GetHistorySnapshot()
        {
            return new List<SentHistoryEntry>(_history);
        }

        public SentHistoryEntry GetLatestSentHistory()
        {
            return _history.Count > 0 ? _history[0] : null;
        }

        public string GetLatestPushedCommit()
        {
            for (int i = 0; i < _history.Count; i++)
            {
                if (_history[i] != null && !string.IsNullOrEmpty(_history[i].PushedCommit))
                {
                    return _history[i].PushedCommit;
                }
            }
            return "";
        }

        public HashSet<string> GetRecentPushedCommits(int maxCount)
        {
            HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int limit = Math.Min(_history.Count, Math.Max(10, maxCount));
            for (int i = 0; i < limit; i++)
            {
                if (_history[i] != null && !string.IsNullOrEmpty(_history[i].PushedCommit))
                {
                    set.Add(_history[i].PushedCommit.Trim());
                }
            }
            return set;
        }

        public bool HasRecentUnpushedRunningTask(int maxAgeHours)
        {
            if (_history.Count == 0) return false;
            SentHistoryEntry latest = _history[0];
            if (latest == null) return false;
            if (!string.IsNullOrEmpty(latest.PushedCommit)) return false;
            if (!string.Equals(latest.Status, "running", StringComparison.OrdinalIgnoreCase)) return false;
            if (latest.SentUtcTicks <= 0) return false;
            double hours = (DateTime.UtcNow - new DateTime(latest.SentUtcTicks, DateTimeKind.Utc)).TotalHours;
            return hours >= 0 && hours <= maxAgeHours;
        }

        public int GetPushedCountToday()
        {
            string today = DateTime.Now.ToString("yyyy-MM-dd");
            int n = 0;
            for (int i = 0; i < _history.Count; i++)
            {
                if (!string.IsNullOrEmpty(_history[i].PushedCommit)
                    && (_history[i].SentLocalTime ?? "").StartsWith(today, StringComparison.Ordinal))
                {
                    n++;
                }
            }
            return n;
        }

        public void RecordSentHistory(QueuedMessage item)
        {
            if (item == null) return;
            string firstLine = (item.Text ?? "").Replace("\r\n", "\n").Split('\n')[0].Trim();
            if (firstLine.Length > 90) firstLine = firstLine.Substring(0, 90) + "...";
            SentHistoryEntry entry = new SentHistoryEntry();
            entry.Id = item.Id;
            entry.Title = firstLine;
            entry.Text = item.Text ?? "";
            entry.SentLocalTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            entry.SentUtcTicks = DateTime.UtcNow.Ticks;
            entry.DurationSeconds = 0;
            entry.PushedCommit = "";
            entry.Status = "running";
            _history.Insert(0, entry);
            if (_history.Count > 200)
            {
                _history.RemoveRange(200, _history.Count - 200);
            }
            SaveHistoryToDisk();
        }

        public void UpdateLatestHistoryResult(string pushedCommit, string status)
        {
            if (_history.Count == 0) return;
            SentHistoryEntry latest = _history[0];
            bool changed = false;
            if (!string.IsNullOrEmpty(pushedCommit) && !string.Equals(latest.PushedCommit, pushedCommit, StringComparison.Ordinal))
            {
                latest.PushedCommit = pushedCommit;
                changed = true;
            }
            if (!string.IsNullOrEmpty(status) && !string.Equals(latest.Status, status, StringComparison.Ordinal))
            {
                latest.Status = status;
                changed = true;
            }
            if (latest.SentUtcTicks > 0 && latest.DurationSeconds <= 0 && (!string.IsNullOrEmpty(pushedCommit) || status == "done"))
            {
                int dur = (int)Math.Max(1, Math.Round((DateTime.UtcNow - new DateTime(latest.SentUtcTicks, DateTimeKind.Utc)).TotalSeconds));
                latest.DurationSeconds = dur;
                changed = true;
            }
            if (changed)
            {
                SaveHistoryToDisk();
                EventHandler handler = Changed;
                if (handler != null) handler(this, EventArgs.Empty);
            }
        }

        public static string WrapWithSafeTemplate(string rawText, AppConfig config)
        {
            string body = (rawText ?? "").Trim();
            if (string.IsNullOrEmpty(body)) return "";
            if (body.Contains("PUSHED:") || body.Contains("DONE:") || body.Contains("【前置基线自检") || body.Contains("【执行与收尾要求】"))
            {
                return body;
            }

            string title = body.Replace("\r\n", "\n").Split('\n')[0].Trim();
            bool isGit = config != null && string.Equals(config.WorkflowProfile, "git", StringComparison.OrdinalIgnoreCase);

            if (config != null && !string.IsNullOrWhiteSpace(config.CustomTemplate))
            {
                string tpl = config.CustomTemplate;
                if (tpl.Contains("{BODY}") || tpl.Contains("{TITLE}"))
                {
                    return tpl.Replace("{TITLE}", title).Replace("{BODY}", body);
                }
                return tpl + "\n\n" + body;
            }

            if (isGit)
            {
                string workDir = (config != null && !string.IsNullOrWhiteSpace(config.ProjectWorkDir))
                    ? config.ProjectWorkDir.Trim()
                    : "当前项目工作目录";
                string branch = (config != null && !string.IsNullOrWhiteSpace(config.ProjectBranch))
                    ? config.ProjectBranch.Trim()
                    : "";
                string branchPushCmd = string.IsNullOrEmpty(branch) ? "git push" : ("git push origin " + branch);
                string notesLine = (config != null && !string.IsNullOrWhiteSpace(config.ProjectNotesPath))
                    ? ("- 验收通过后在 " + config.ProjectNotesPath.Trim() + " 追加本次记录；\n")
                    : "";

                return "【开发任务】" + title + "\n\n"
                    + "【前置基线自检（必须先执行）】\n"
                    + "1. 进入工作目录 " + workDir + (string.IsNullOrEmpty(branch) ? "" : ("（目标分支 " + branch + "）")) + "。\n"
                    + "2. 执行 git fetch origin && git pull --ff-only 对齐远端，确认 git status 干净；若有意外脏文件冲突立即输出 BLOCKED: [ENV] <原因> 停手汇报。\n\n"
                    + "【任务内容】\n" + body + "\n\n"
                    + "【强制收尾与防丢盘（必须执行）】\n"
                    + "- 禁止中途仅做阶段汇报就停止，也禁止把代码/测试未攻克写成 BLOCKED 停工；若某子模块已独立验收通过可先单独 commit+push 落袋再续攻剩余难点；仅外部权限/脏文件冲突/磁盘满才允许输出 BLOCKED: [ENV] <原因>；\n"
                    + notesLine
                    + "- 验收通过后立即 git add、git commit 并 " + branchPushCmd + "；\n"
                    + "- 回复最后一行必须严格输出：PUSHED: <7位commit> | <变更文件数>";
            }

            return "【任务】" + title + "\n\n"
                + "【任务内容】\n" + body + "\n\n"
                + "【执行与收尾要求】\n"
                + "- 请持续推进直至全部完成，不要中途仅做阶段汇报就停下；\n"
                + "- 遇到细节或技术问题请自行分析解决，无需反复确认；仅当缺少外部权限或必要资料确实无法继续时，输出：BLOCKED: [ENV] <原因>；\n"
                + "- 全部完成后，请在回复最后一行输出：DONE: <一句话完成摘要>";
        }

        public void WriteOutbox(
            bool dotBusy,
            string dotDetail,
            int remainBufferSec,
            string lastReplySnippet,
            string lastPushedCommit,
            bool needsAttention,
            string attentionReason,
            int autoContinueCount,
            int maxAutoContinue,
            bool expectsPush)
        {
            try
            {
                Directory.CreateDirectory(AppConfig.DataDir);
                QueuedMessage head = PeekFirst();
                string nextTitle = head == null ? "" : (head.Text ?? "").Replace("\r\n", "\n").Split('\n')[0].Trim();
                Dictionary<string, object> obj = new Dictionary<string, object>();
                obj["UpdatedLocalTime"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                obj["SendMode"] = _data.SendMode;
                obj["IdleBufferSeconds"] = _data.IdleBufferSeconds;
                obj["IsPaused"] = _data.IsPaused;
                obj["QueueCount"] = _data.Items.Count;
                obj["NextTaskTitle"] = nextTitle;
                obj["DotBusy"] = dotBusy;
                obj["DotDetail"] = dotDetail ?? "";
                obj["RemainBufferSeconds"] = remainBufferSec;
                obj["LastReplySnippet"] = lastReplySnippet ?? "";
                obj["LastPushedCommit"] = lastPushedCommit ?? "";
                obj["PushedCountToday"] = GetPushedCountToday();
                obj["NeedsAttention"] = needsAttention;
                obj["AttentionReason"] = attentionReason ?? "";
                obj["AutoContinueCount"] = autoContinueCount;
                obj["MaxAutoContinuePerTask"] = maxAutoContinue;
                obj["ExpectsPush"] = expectsPush;
                obj["MaxParallel"] = _data.MaxParallel;
                obj["MaxRustHeavy"] = _data.MaxRustHeavy;
                obj["InFlightCount"] = _data.InFlight != null ? _data.InFlight.Count : 0;
                obj["InFlightKeys"] = GetInFlightSummary();
                obj["CompletedTaskCount"] = _data.CompletedTaskKeys != null ? _data.CompletedTaskKeys.Count : 0;
                string holdWhy;
                QueuedMessage nextReady = PickNextReadyMessage(out holdWhy);
                obj["NextReadyTaskKey"] = nextReady != null ? (nextReady.TaskKey ?? "") : "";
                obj["DagHoldReason"] = holdWhy ?? "";
                if (_history.Count > 0)
                {
                    obj["LatestSentTitle"] = _history[0].Title ?? "";
                    obj["LatestSentTime"] = _history[0].SentLocalTime ?? "";
                    obj["LatestSentStatus"] = _history[0].Status ?? "";
                }

                JavaScriptSerializer ser = new JavaScriptSerializer();
                string json = ser.Serialize(obj);
                string tmp = OutboxFilePath + ".tmp";
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                if (File.Exists(OutboxFilePath)) File.Delete(OutboxFilePath);
                File.Move(tmp, OutboxFilePath);
            }
            catch { }
        }

        public void AppendChatMirror(string role, string text, string pushedCommit)
        {
            try
            {
                string clean = (text ?? "").Trim();
                if (clean.Length < 2) return;
                string sig = role + "|" + clean.Length + "|" + (clean.Length > 120 ? clean.Substring(0, 60) + clean.Substring(clean.Length - 60) : clean);
                if (string.Equals(sig, _lastMirroredSignature, StringComparison.Ordinal)) return;
                _lastMirroredSignature = sig;

                Directory.CreateDirectory(AppConfig.DataDir);
                string ts = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                Dictionary<string, object> row = new Dictionary<string, object>();
                row["time"] = ts;
                row["role"] = role;
                row["pushed"] = pushedCommit ?? "";
                row["text"] = clean;
                JavaScriptSerializer ser = new JavaScriptSerializer();
                File.AppendAllText(ChatMirrorJsonlPath, ser.Serialize(row) + Environment.NewLine, new UTF8Encoding(false));

                string dailyMd = Path.Combine(AppConfig.DataDir, "chat_mirror_" + DateTime.Now.ToString("yyyy-MM-dd") + ".md");
                string block = "\n### [" + ts + "] " + role + (string.IsNullOrEmpty(pushedCommit) ? "" : (" (`" + pushedCommit + "`)")) + "\n\n" + clean + "\n";
                File.AppendAllText(dailyMd, block, new UTF8Encoding(false));
            }
            catch { }
        }

        private static List<SentHistoryEntry> LoadHistoryFromDisk()
        {
            try
            {
                if (File.Exists(HistoryFilePath))
                {
                    string json = File.ReadAllText(HistoryFilePath, Encoding.UTF8);
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    ser.MaxJsonLength = 16 * 1024 * 1024;
                    List<SentHistoryEntry> list = ser.Deserialize<List<SentHistoryEntry>>(json);
                    if (list != null) return list;
                }
            }
            catch { }
            return new List<SentHistoryEntry>();
        }

        private void SaveHistoryToDisk()
        {
            try
            {
                Directory.CreateDirectory(AppConfig.DataDir);
                JavaScriptSerializer ser = new JavaScriptSerializer();
                ser.MaxJsonLength = 16 * 1024 * 1024;
                string json = ser.Serialize(_history);
                string tmp = HistoryFilePath + ".tmp";
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                if (File.Exists(HistoryFilePath)) File.Delete(HistoryFilePath);
                File.Move(tmp, HistoryFilePath);
            }
            catch { }
        }

        public void ClearAll()
        {
            if (_data.Items.Count == 0) return;
            _data.Items.Clear();
            _data.NextSendUtcTicks = 0;
            _data.RemainingSecondsWhenPaused = 0;
            SaveAndNotify();
        }

        public void SetSendMode(string mode)
        {
            string normalized = string.Equals(mode, "interval", StringComparison.OrdinalIgnoreCase)
                ? "interval"
                : "smart";
            if (string.Equals(_data.SendMode, normalized, StringComparison.OrdinalIgnoreCase)) return;

            _data.SendMode = normalized;
            if (_data.Items.Count > 0 && !_data.IsPaused)
            {
                if (normalized == "interval")
                {
                    ScheduleNextFromNow();
                }
                else
                {
                    _data.NextSendUtcTicks = DateTime.UtcNow.AddSeconds(3).Ticks;
                }
            }
            SaveAndNotify();
        }

        public void SetIntervalMinutes(int minutes)
        {
            if (minutes < 1) minutes = 1;
            if (minutes > 1440) minutes = 1440;
            if (_data.IntervalMinutes == minutes) return;

            _data.IntervalMinutes = minutes;

            if (_data.Items.Count > 0)
            {
                int maxSeconds = minutes * 60;
                if (_data.IsPaused)
                {
                    if (_data.RemainingSecondsWhenPaused <= 0 || _data.RemainingSecondsWhenPaused > maxSeconds)
                    {
                        _data.RemainingSecondsWhenPaused = maxSeconds;
                    }
                }
                else
                {
                    int remain = GetRemainingSeconds();
                    if (remain > maxSeconds || _data.NextSendUtcTicks <= 0)
                    {
                        ScheduleNextFromNow();
                    }
                }
            }

            SaveAndNotify();
        }

        public void SetIdleBufferSeconds(int seconds)
        {
            if (seconds < 5) seconds = 5;
            if (seconds > 3600) seconds = 3600;
            if (_data.IdleBufferSeconds == seconds) return;
            _data.IdleBufferSeconds = seconds;
            SaveAndNotify();
        }

        public void SetPaused(bool paused)
        {
            if (_data.IsPaused == paused) return;

            if (paused)
            {
                if (_data.Items.Count > 0)
                {
                    int rem = GetRemainingSeconds();
                    _data.RemainingSecondsWhenPaused = rem > 0 ? rem : _data.IntervalMinutes * 60;
                }
                else
                {
                    _data.RemainingSecondsWhenPaused = 0;
                }
                _data.IsPaused = true;
                _data.NextSendUtcTicks = 0;
            }
            else
            {
                _data.IsPaused = false;
                if (_data.Items.Count > 0)
                {
                    int rem = _data.RemainingSecondsWhenPaused;
                    if (rem <= 0) rem = _data.IntervalMinutes * 60;
                    _data.NextSendUtcTicks = DateTime.UtcNow.AddSeconds(rem).Ticks;
                }
                else
                {
                    _data.NextSendUtcTicks = 0;
                }
                _data.RemainingSecondsWhenPaused = 0;
            }

            SaveAndNotify();
        }

        public void PostponeNextBySeconds(int seconds)
        {
            if (seconds < 1) seconds = 1;
            if (_data.Items.Count == 0 || _data.IsPaused) return;
            _data.NextSendUtcTicks = DateTime.UtcNow.AddSeconds(seconds).Ticks;
            SaveAndNotify();
        }

        public void ResumeAfterRestart()
        {
            // Restore queue state cleanly on startup WITHOUT silently overriding an intentional user pause.
            if (_data.Items.Count == 0)
            {
                _data.IsPaused = false;
                _data.NextSendUtcTicks = 0;
                _data.RemainingSecondsWhenPaused = 0;
                SaveToDisk();
                return;
            }

            if (!_data.IsPaused && _data.NextSendUtcTicks <= 0)
            {
                ScheduleNextFromNow();
                SaveToDisk();
            }
        }

        public bool IsDueNow()
        {
            if (_data.IsPaused || _data.Items.Count == 0) return false;
            if (_data.NextSendUtcTicks <= 0) return false;
            return DateTime.UtcNow.Ticks >= _data.NextSendUtcTicks;
        }

        public int GetRemainingSeconds()
        {
            if (_data.Items.Count == 0) return 0;
            if (_data.IsPaused)
            {
                return Math.Max(0, _data.RemainingSecondsWhenPaused);
            }
            if (_data.NextSendUtcTicks <= 0) return 0;
            TimeSpan diff = new DateTime(_data.NextSendUtcTicks, DateTimeKind.Utc) - DateTime.UtcNow;
            int sec = (int)Math.Ceiling(diff.TotalSeconds);
            return sec < 0 ? 0 : sec;
        }

        private void ScheduleNextFromNow()
        {
            _data.NextSendUtcTicks = DateTime.UtcNow.AddMinutes(_data.IntervalMinutes).Ticks;
        }

        private int FindIndex(string id)
        {
            if (string.IsNullOrEmpty(id)) return -1;
            for (int i = 0; i < _data.Items.Count; i++)
            {
                if (string.Equals(_data.Items[i].Id, id, StringComparison.Ordinal))
                {
                    return i;
                }
            }
            return -1;
        }

        private void Sanitize()
        {
            if (!string.Equals(_data.SendMode, "smart", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(_data.SendMode, "interval", StringComparison.OrdinalIgnoreCase))
            {
                _data.SendMode = "smart";
            }
            if (_data.IdleBufferSeconds <= 0) _data.IdleBufferSeconds = 30;
            if (_data.IdleBufferSeconds < 5) _data.IdleBufferSeconds = 5;
            if (_data.IdleBufferSeconds > 3600) _data.IdleBufferSeconds = 3600;
            if (_data.IntervalMinutes < 1) _data.IntervalMinutes = 5;
            if (_data.IntervalMinutes > 1440) _data.IntervalMinutes = 1440;
            if (_data.MaxParallel < 1) _data.MaxParallel = 1;
            if (_data.MaxParallel > 8) _data.MaxParallel = 8;
            if (_data.MaxRustHeavy < 1) _data.MaxRustHeavy = 1;
            if (_data.MaxRustHeavy > _data.MaxParallel) _data.MaxRustHeavy = _data.MaxParallel;
            if (_data.InFlight == null) _data.InFlight = new List<InFlightTask>();
            if (_data.CompletedTaskKeys == null) _data.CompletedTaskKeys = new List<string>();
            if (_data.Items == null) _data.Items = new List<QueuedMessage>();

            for (int i = _data.Items.Count - 1; i >= 0; i--)
            {
                QueuedMessage m = _data.Items[i];
                if (m == null || string.IsNullOrWhiteSpace(m.Text))
                {
                    _data.Items.RemoveAt(i);
                    continue;
                }
                if (string.IsNullOrWhiteSpace(m.Id))
                {
                    m.Id = Guid.NewGuid().ToString("N");
                }
                if (m.DependsOn == null) m.DependsOn = new List<string>();
                if (m.MatchKeywords == null) m.MatchKeywords = new List<string>();
                if (m.TaskKey == null) m.TaskKey = "";
                if (m.Lane == null) m.Lane = "";
                if (m.WriteScope == null) m.WriteScope = "";
            }
        }

        private static MessageQueueData LoadFromDisk()
        {
            try
            {
                if (File.Exists(QueueFilePath))
                {
                    string json = File.ReadAllText(QueueFilePath, Encoding.UTF8);
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    ser.MaxJsonLength = 16 * 1024 * 1024;
                    MessageQueueData loaded = ser.Deserialize<MessageQueueData>(json);
                    if (loaded != null)
                    {
                        return loaded;
                    }
                }
            }
            catch { }
            return new MessageQueueData();
        }

        public int IngestInbox()
        {
            string inbox = InboxFilePath;
            if (!File.Exists(inbox)) return 0;

            string processing = inbox + ".processing";
            try
            {
                if (File.Exists(processing))
                {
                    File.Delete(processing);
                }
                File.Move(inbox, processing);
            }
            catch
            {
                // External writer may still be finishing; retry on next tick.
                return 0;
            }

            try
            {
                string json = File.ReadAllText(processing, Encoding.UTF8);
                JavaScriptSerializer ser = new JavaScriptSerializer();
                ser.MaxJsonLength = 16 * 1024 * 1024;
                object parsed = ser.DeserializeObject(json);

                bool clearExisting = false;
                bool pauseAfter = false;
                bool hasMetaUpdate = false;
                List<QueuedMessage> parsedItems = new List<QueuedMessage>();

                Dictionary<string, object> dict = parsed as Dictionary<string, object>;
                if (dict != null)
                {
                    object clearVal;
                    if (dict.TryGetValue("ClearExisting", out clearVal) && clearVal is bool)
                    {
                        clearExisting = (bool)clearVal;
                    }
                    object pauseVal;
                    if (dict.TryGetValue("PauseAfterIngest", out pauseVal) && pauseVal is bool)
                    {
                        pauseAfter = (bool)pauseVal;
                    }
                    object mpVal;
                    if (dict.TryGetValue("MaxParallel", out mpVal) && mpVal is int)
                    {
                        int mp = (int)mpVal;
                        if (mp < 1) mp = 1;
                        if (mp > 8) mp = 8;
                        _data.MaxParallel = mp;
                        hasMetaUpdate = true;
                    }
                    object mrVal;
                    if (dict.TryGetValue("MaxRustHeavy", out mrVal) && mrVal is int)
                    {
                        int mr = (int)mrVal;
                        if (mr < 1) mr = 1;
                        if (mr > _data.MaxParallel) mr = _data.MaxParallel;
                        _data.MaxRustHeavy = mr;
                        hasMetaUpdate = true;
                    }
                    object repCompVal;
                    bool replaceCompleted = dict.TryGetValue("ReplaceCompleted", out repCompVal) && repCompVal is bool && (bool)repCompVal;
                    object compVal;
                    if (dict.TryGetValue("CompletedTaskKeys", out compVal))
                    {
                        if (replaceCompleted) _data.CompletedTaskKeys.Clear();
                        List<string> keys = ExtractStringList(compVal);
                        for (int k = 0; k < keys.Count; k++) AddCompletedKeyInternal(keys[k]);
                        hasMetaUpdate = true;
                    }
                    object markCompVal;
                    if (dict.TryGetValue("MarkCompleted", out markCompVal))
                    {
                        List<string> keys = ExtractStringList(markCompVal);
                        for (int k = 0; k < keys.Count; k++)
                        {
                            string ck = keys[k];
                            AddCompletedKeyInternal(ck);
                            for (int j = _data.InFlight.Count - 1; j >= 0; j--)
                            {
                                if (_data.InFlight[j] != null && string.Equals(_data.InFlight[j].TaskKey, ck, StringComparison.OrdinalIgnoreCase))
                                {
                                    _data.InFlight.RemoveAt(j);
                                }
                            }
                        }
                        hasMetaUpdate = true;
                    }
                    object repInfVal;
                    bool replaceInFlight = dict.TryGetValue("ReplaceInFlight", out repInfVal) && repInfVal is bool && (bool)repInfVal;
                    object infVal;
                    if (dict.TryGetValue("InFlight", out infVal))
                    {
                        if (replaceInFlight) _data.InFlight.Clear();
                        ExtractInFlightTasks(infVal, _data.InFlight);
                        hasMetaUpdate = true;
                    }
                    object itemsVal;
                    if (dict.TryGetValue("Items", out itemsVal))
                    {
                        ExtractInboxMessages(itemsVal, parsedItems);
                    }
                }
                else
                {
                    ExtractInboxMessages(parsed, parsedItems);
                }

                try { File.Delete(processing); } catch { }

                if (parsedItems.Count == 0 && !clearExisting && !hasMetaUpdate)
                {
                    return 0;
                }

                if (clearExisting)
                {
                    _data.Items.Clear();
                    _data.NextSendUtcTicks = 0;
                    _data.RemainingSecondsWhenPaused = 0;
                }

                if (pauseAfter && !_data.IsPaused)
                {
                    _data.IsPaused = true;
                    _data.RemainingSecondsWhenPaused = _data.IntervalMinutes * 60;
                    _data.NextSendUtcTicks = 0;
                }

                int added = 0;
                bool wasEmpty = _data.Items.Count == 0;
                for (int i = 0; i < parsedItems.Count; i++)
                {
                    QueuedMessage item = parsedItems[i];
                    if (item == null || string.IsNullOrWhiteSpace(item.Text)) continue;
                    item.Text = item.Text.Trim();
                    _data.Items.Add(item);
                    added++;
                }

                if (added > 0 && wasEmpty)
                {
                    if (_data.IsPaused)
                    {
                        _data.RemainingSecondsWhenPaused = _data.IntervalMinutes * 60;
                        _data.NextSendUtcTicks = 0;
                    }
                    else if (IsSmartMode)
                    {
                        _data.NextSendUtcTicks = DateTime.UtcNow.AddSeconds(3).Ticks;
                    }
                    else
                    {
                        ScheduleNextFromNow();
                    }
                }

                if (added > 0 || clearExisting || hasMetaUpdate)
                {
                    Sanitize();
                    SaveAndNotify();
                }
                return added;
            }
            catch
            {
                try
                {
                    string errPath = inbox + ".error";
                    if (File.Exists(errPath)) File.Delete(errPath);
                    if (File.Exists(processing)) File.Move(processing, errPath);
                }
                catch { }
                return 0;
            }
        }

        private static List<string> ExtractStringList(object node)
        {
            List<string> list = new List<string>();
            object[] arr = node as object[];
            if (arr == null) return list;
            for (int i = 0; i < arr.Length; i++)
            {
                string s = arr[i] as string;
                if (!string.IsNullOrWhiteSpace(s)) list.Add(s.Trim());
            }
            return list;
        }

        private static void ExtractInFlightTasks(object node, List<InFlightTask> output)
        {
            object[] arr = node as object[];
            if (arr == null) return;
            for (int i = 0; i < arr.Length; i++)
            {
                Dictionary<string, object> obj = arr[i] as Dictionary<string, object>;
                if (obj == null) continue;
                InFlightTask t = new InFlightTask();
                object v;
                if (obj.TryGetValue("Id", out v) && v is string) t.Id = ((string)v).Trim();
                if (obj.TryGetValue("TaskKey", out v) && v is string) t.TaskKey = ((string)v).Trim();
                if (obj.TryGetValue("Title", out v) && v is string) t.Title = ((string)v).Trim();
                if (obj.TryGetValue("Lane", out v) && v is string) t.Lane = ((string)v).Trim();
                if (obj.TryGetValue("WriteScope", out v) && v is string) t.WriteScope = ((string)v).Trim();
                if (obj.TryGetValue("Exclusive", out v) && v is bool) t.Exclusive = (bool)v;
                if (obj.TryGetValue("Legacy", out v) && v is bool) t.Legacy = (bool)v;
                if (obj.TryGetValue("MatchKeywords", out v)) t.MatchKeywords = ExtractStringList(v);
                if (string.IsNullOrEmpty(t.Id)) t.Id = Guid.NewGuid().ToString("N");
                if (string.IsNullOrEmpty(t.TaskKey)) continue;
                t.SentUtcTicks = DateTime.UtcNow.AddSeconds(-(arr.Length - i)).Ticks;
                output.Add(t);
            }
        }

        private static void ExtractInboxMessages(object node, List<QueuedMessage> output)
        {
            object[] arr = node as object[];
            if (arr == null) return;
            for (int i = 0; i < arr.Length; i++)
            {
                string s = arr[i] as string;
                if (s != null)
                {
                    QueuedMessage qm = new QueuedMessage(s);
                    ParseInlineDagHeaders(qm);
                    output.Add(qm);
                    continue;
                }
                Dictionary<string, object> obj = arr[i] as Dictionary<string, object>;
                if (obj != null)
                {
                    object textVal;
                    if ((obj.TryGetValue("Text", out textVal) || obj.TryGetValue("text", out textVal))
                        && textVal is string)
                    {
                        QueuedMessage qm = new QueuedMessage((string)textVal);
                        object v;
                        if (obj.TryGetValue("TaskKey", out v) && v is string) qm.TaskKey = ((string)v).Trim();
                        if (obj.TryGetValue("Lane", out v) && v is string) qm.Lane = ((string)v).Trim();
                        if (obj.TryGetValue("WriteScope", out v) && v is string) qm.WriteScope = ((string)v).Trim();
                        if (obj.TryGetValue("Exclusive", out v) && v is bool) qm.Exclusive = (bool)v;
                        if (obj.TryGetValue("DependsOn", out v)) qm.DependsOn = ExtractStringList(v);
                        if (obj.TryGetValue("MatchKeywords", out v)) qm.MatchKeywords = ExtractStringList(v);
                        ParseInlineDagHeaders(qm);
                        output.Add(qm);
                    }
                }
            }
        }

        private static void ParseInlineDagHeaders(QueuedMessage qm)
        {
            if (qm == null || string.IsNullOrWhiteSpace(qm.Text)) return;
            string head = qm.Text.Length > 400 ? qm.Text.Substring(0, 400) : qm.Text;
            if (string.IsNullOrEmpty(qm.TaskKey))
            {
                Match m = Regex.Match(head, @"\[TASK_ID\s*[:：]\s*([A-Za-z0-9_-]+)\]", RegexOptions.IgnoreCase);
                if (m.Success) qm.TaskKey = m.Groups[1].Value.Trim();
            }
            if (string.IsNullOrEmpty(qm.Lane))
            {
                Match m = Regex.Match(head, @"\[LANE\s*[:：]\s*([A-Za-z0-9_-]+)\]", RegexOptions.IgnoreCase);
                if (m.Success) qm.Lane = m.Groups[1].Value.Trim();
            }
            if (string.IsNullOrEmpty(qm.WriteScope))
            {
                Match m = Regex.Match(head, @"\[WRITE_SCOPE\s*[:：]\s*([A-Za-z0-9_/-]+)\]", RegexOptions.IgnoreCase);
                if (m.Success) qm.WriteScope = m.Groups[1].Value.Trim();
            }
            if (qm.DependsOn.Count == 0)
            {
                Match m = Regex.Match(head, @"\[DEPENDS_ON\s*[:：]\s*([^\]]+)\]", RegexOptions.IgnoreCase);
                if (m.Success)
                {
                    string[] parts = m.Groups[1].Value.Split(new char[] { ',', '，', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries);
                    for (int i = 0; i < parts.Length; i++)
                    {
                        string p = parts[i].Trim();
                        if (p.Length > 0 && !string.Equals(p, "NONE", StringComparison.OrdinalIgnoreCase) && p != "-")
                        {
                            qm.DependsOn.Add(p);
                        }
                    }
                }
            }
        }

        private void SaveAndNotify()
        {
            SaveToDisk();
            EventHandler handler = Changed;
            if (handler != null)
            {
                handler(this, EventArgs.Empty);
            }
        }

        public void SaveToDisk()
        {
            try
            {
                Directory.CreateDirectory(AppConfig.DataDir);
                JavaScriptSerializer ser = new JavaScriptSerializer();
                ser.MaxJsonLength = 16 * 1024 * 1024;
                string json = ser.Serialize(_data);
                string tmp = QueueFilePath + ".tmp";
                File.WriteAllText(tmp, json, Encoding.UTF8);
                if (File.Exists(QueueFilePath))
                {
                    File.Delete(QueueFilePath);
                }
                File.Move(tmp, QueueFilePath);
            }
            catch { }
        }
    }
}
