using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Web.Script.Serialization;

namespace DotFloatChat
{
    // Compile only the queue and receipt sources against this private test path.
    internal class AppConfig
    {
        public static readonly string DataDir = Path.Combine(Path.GetTempPath(), "DotReceipts-" + Guid.NewGuid().ToString("N"));
        public string ProjectBranch = "", ProjectNotesPath = "", ProjectWorkDir = "", CustomTemplate = "", WorkflowProfile = "git";
    }

    internal static class ReceiptTests
    {
        private static int checks;
        private static void Check(bool ok, string name)
        {
            if (!ok) throw new Exception("FAILED: " + name);
            ++checks;
        }

        private static void Send(MessageQueueStore q, string key)
        {
            var m = q.Enqueue("[TASK_ID: " + key + "]\n[DEPENDS_ON: P2_ARC]");
            m.TaskKey = key;
            q.RecordSentHistory(m);
            Check(q.MarkSent(m.Id), "dispatch " + key);
        }

        private static void Main(string[] args)
        {
            Directory.CreateDirectory(AppConfig.DataDir);
            var q = new MessageQueueStore();
            File.WriteAllText(MessageQueueStore.InboxFilePath,
                "{\"MaxParallel\":6,\"MaxRustHeavy\":1,\"ParallelReminder\":\"Check disk\"}");
            q.IngestInbox();
            Check(q.MaxParallel == 6 && q.MaxRustHeavy == 1 && q.ParallelReminder == "Check disk", "limits");
            foreach (var key in new[] { "W33_6", "P2_2", "BPA_RUST", "P2_ARC", "P2_PI", "P2_SVC" }) Send(q, key);
            int resumed = 0;
            q.Resumed += delegate { ++resumed; };
            q.UpdateLatestHistoryResult("", "blocked");
            q.SetPaused(true);
            Check(q.IsPaused && resumed == 0 && q.GetHistorySnapshot()[0].Status=="blocked", "pause retained");
            q.SetPaused(false);
            q.SetPaused(false);
            Check(!q.IsPaused && resumed==1 && q.GetHistorySnapshot()[0].Status=="running" && q.InFlightCount==6,
                "one resume transition across entry points");
            q.UpdateLatestHistoryResult("", "blocked");
            var prior = q.GetHistorySnapshot()[0];
            Action<bool> resumeState = attention => File.WriteAllText(MessageQueueStore.OutboxFilePath,
                new JavaScriptSerializer().Serialize(new {IsPaused=false,NeedsAttention=attention,LatestSentStatus="blocked",LatestSentTime=prior.SentLocalTime}));
            resumeState(true);
            q=new MessageQueueStore();
            Check(q.GetHistorySnapshot()[0].Status=="blocked","real blocker stays visible");
            resumeState(false);
            q=new MessageQueueStore();
            Check(q.GetHistorySnapshot()[0].Status=="running" && q.CompletedTaskCount==0,"stale blocked label reconciled by instance");

            var child = q.Enqueue("child");
            child.TaskKey = "CHILD"; child.DependsOn.Add("P2_ARC");
            string hold;
            Check(q.PickNextReadyMessage(out hold) == null && q.InFlightCount == 6, "full");
            var external = q.GetInFlightSnapshot().Single(t => t.TaskKey == "P2_ARC");
            Action<string,string> change = (id, action) => {
                File.WriteAllText(MessageQueueStore.InboxFilePath, new JavaScriptSerializer().Serialize(
                    new { WaitChange = new { Id = id, TaskKey = "P2_ARC", Action = action } }));
                q.IngestInbox();
            };
            change("old-instance","EXTERNAL");
            Check(q.InFlightCount == 6, "stale wait ignored");
            change(external.Id,"EXTERNAL");
            q = new MessageQueueStore();
            Check(q.InFlightCount == 5 && !q.GetInFlightSummary().Contains("P2_ARC"), "persist external wait");
            Check(q.PickNextReadyMessage(out hold) == null && q.CompletedTaskCount == 0, "waiting keeps dependency");
            var independent = q.Enqueue("independent"); independent.TaskKey="FREE";
            Check(q.PickNextReadyMessage(out hold).Id == independent.Id, "backfill ready only");
            q.RemoveById(independent.Id);
            change(external.Id,"RESUME");
            Check(q.InFlightCount == 6 && q.GetInFlightSnapshot().Single(t=>t.TaskKey=="P2_ARC").Id == external.Id, "resume identity");
            const string pi = "PUSHED: 0b0cece | 4 | P2_PI";
            const string arc = "PUSHED: b1dbd2f | 5 | P2_ARC";
            const string summary = "刚完成并推送 P2_ARC、P2_PI，现在还剩 3 路。";
            const string progress = "P2_ARC 的接续子项已经实际验收并推送，提交 b1dbd2f（5个文件）。";
            const string partialLine = "PARTIAL_PUSH: b1dbd2f | 5 | P2_ARC";
            var before = q.GetInFlightSnapshot();
            var partialReview = new ReceiptReview();
            foreach (var part in new[] {progress, partialLine, "P2_ARC 只报进度，未闭环", "部分推送"})
            {
                string contradictory = part + "\n" + arc;
                Check(CompletionReceipt.Extract(contradictory, true, true, before).Count == 0, "hold "+part);
                Check(q.CompleteInFlightByReceipt("b1dbd2f","P2_ARC",contradictory) == "", "queue guard "+part);
                partialReview.Observe(contradictory,before,DateTime.UtcNow);
            }
            Check(CompletionReceipt.Extract("~~~\n"+arc+"\n~~~",true,true).Count == 0,"quoted example");
            Check(CompletionReceipt.Extract(partialLine,true,true).Count == 0,"partial is not a full receipt");
            var mixed = CompletionReceipt.Extract(progress+"\n"+partialLine+"\n"+arc+"\n"+pi,true,true,before);
            Check(mixed.Count == 1 && mixed[0].TaskKey == "P2_PI","mixed reply closes only explicit whole task");
            Check(partialReview.DueKeys(before,DateTime.UtcNow.AddMinutes(1))=="","no receipt reminder for partial progress");
            Check(q.InFlightCount==6 && q.CompletedTaskCount==0 && q.PickNextReadyMessage(out hold)==null,"progress keeps DAG intact");
            string demandToken = new string('c',40);
            string request = "【本地接单】"+demandToken+" independent work";
            string file = Path.Combine(AppConfig.DataDir,"auxiliary.json");
            var js = new JavaScriptSerializer();
            File.WriteAllText(MessageQueueStore.InboxFilePath,js.Serialize(new{ParallelReminder="Check disk\n"+request,Items=new object[0]}));
            q.IngestInbox();
            Check(q.PendingDemand()=="" && q.ParallelReminder=="Check disk","offline worker never requests");
            File.WriteAllText(file,js.Serialize(new {Demand=new {pending=demandToken},LastPartialPush=new {task="P2_ARC",commit="b1dbd2f"}}));
            Check(q.PendingDemand()==request,"active worker requests without a queue item");
            File.SetLastWriteTimeUtc(file,DateTime.UtcNow.AddMinutes(-5));
            Check(q.PendingDemand()=="","stale worker suppressed");
            File.WriteAllText(file,js.Serialize(new {Demand=new {pending=""}}));
            Check(q.PendingDemand()=="","new work cancels request");
            File.WriteAllText(file,js.Serialize(new {Demand=new {pending=demandToken}}));
            q.ReminderSent("unrelated");
            Check(q.PendingDemand()==request,"wait for actual dispatch");
            q.ReminderSent(q.ParallelReminder);
            Check(q.PendingDemand()=="" && q.ParallelReminder=="Check disk" && q.InFlightCount==6,"one send, no slot");
            File.WriteAllText(MessageQueueStore.InboxFilePath,js.Serialize(new {ParallelReminder="Check disk"}));
            q.IngestInbox();
            File.Delete(file);
            var both = CompletionReceipt.Extract(arc + "\r\n" + pi + "\n" + arc, true, true);
            Check(both.Count == 2 && both[0].TaskKey == "P2_ARC" && both[1].TaskKey == "P2_PI", "two lines");
            Check(CompletionReceipt.Extract(arc + " " + pi, true, true).Count == 2, "soft break");
            Check(CompletionReceipt.Extract(arc + "\n" + pi.Replace("0b0cece", "b1dbd2f"), true, true).Count == 2, "one commit with two explicit keys");
            Check(CompletionReceipt.Extract(arc + "\n" + new string('z', 12000), true, true).Count == 1, "long reply");
            Check(CompletionReceipt.Extract("**PUSHED：b1dbd2f ｜ 5 个文件 ｜ P2_ARC**", true, true).Count == 1, "decorated");
            Check(CompletionReceipt.Extract("DONE: ok", true, false).Count == 0, "git only");
            Check(CompletionReceipt.Extract("DONE: ok", false, false).Count == 1, "general mode");
            Check(CompletionReceipt.Extract("部分推送\n" + arc, true, false).Count == 0, "serial partial");
            Check(CompletionReceipt.Extract(summary, true, true).Count == 0, "summary is not proof");
            foreach (string invalid in new[] { "PUSHED: 1234567 | 1 | P2_ARC", "PUSHED: cafed00 | 5 |",
                "PUSHED: b1dbd2f | 5 | TASK_ID", "PUSHED: b1dbd2f | 5 | P2_ARC 本条未完", "PUSHED: b1dbd2f | | P2_ARC" })
                Check(CompletionReceipt.Extract(invalid, true, true).Count == 0, invalid);

            var m = both[1];
            Check(q.CompleteInFlightByReceipt(m.Receipt, m.TaskKey, m.ContextText) == "P2_PI", "pi");
            Check(q.CompleteInFlightByReceipt(m.Receipt, m.TaskKey, "P2_2") == "", "duplicate");
            Check(q.CompleteInFlightByReceipt("badcafe", "UNKNOWN", "P2_ARC") == "", "unknown");
            Check(q.CompleteInFlightByReceipt("b1dbd2f", "", summary) == "", "incomplete");
            Check(q.InFlightCount == 5 && q.PickNextReadyMessage(out hold) == null, "unrelated jobs held");
            var review = new ReceiptReview();
            DateTime now = DateTime.UtcNow;
            review.Observe(summary, q.GetInFlightSnapshot(), now);
            review.Observe("W33_6 已推送部分，任务未完成。", q.GetInFlightSnapshot(), now);
            Check(review.DueKeys(q.GetInFlightSnapshot(), now) == "", "grace period");
            Check(review.DueKeys(q.GetInFlightSnapshot(), now.AddSeconds(40)) == "P2_ARC", "only missing ID");
            review.Sent();
            review.Observe(summary, q.GetInFlightSnapshot(), now.AddMinutes(3));
            Check(review.DueKeys(q.GetInFlightSnapshot(), now.AddMinutes(4)) == "", "no repeated request");
            var missing = new ReceiptReview();
            missing.Observe("PUSHED: b1dbd2f | 5", q.GetInFlightSnapshot(), now, true);
            Check(missing.DueKeys(q.GetInFlightSnapshot(), now.AddMinutes(1)).Contains("P2_ARC"), "unnamed review");
            q = new MessageQueueStore();
            Check(q.InFlightCount == 5 && q.ParallelReminder == "Check disk", "restart");
            Check(q.CompleteInFlightByReceipt("b1dbd2f", "p2_arc", arc) == "P2_ARC", "reconciliation");
            Check(q.PickNextReadyMessage(out hold).TaskKey == "CHILD", "DAG released");
            Check(q.GetHistorySnapshot().Single(h => h.Text.StartsWith("[TASK_ID: P2_ARC]")).PushedCommit == "b1dbd2f", "correct history");
            Check(q.GetHistorySnapshot().Count(h => h.Status == "done") == 2, "no other history touched");
            File.WriteAllText(MessageQueueStore.InboxFilePath, "{\"MarkCompleted\":[\"BPA_RUST\"]}");
            q.IngestInbox();
            q = new MessageQueueStore();
            Check(q.GetHistorySnapshot().Single(h => h.Text.StartsWith("[TASK_ID: BPA_RUST]")).Status == "done", "manual history synced");
            Check(q.GetInFlightSummary() == "W33_6,P2_2,P2_SVC", "preserve all live tasks");
            var previous = q.GetHistorySnapshot();
            // The older task finishes after the more recently dispatched one.
            var slow = previous.Single(h => h.PushedCommit == "b1dbd2f");
            var fast = previous.Single(h => h.PushedCommit == "0b0cece");
            slow.SentUtcTicks = now.AddMinutes(-15).Ticks;
            slow.DurationSeconds = 810;
            fast.SentUtcTicks = now.AddMinutes(-5).Ticks;
            fast.DurationSeconds = 30;
            previous.Single(h => h.Text.StartsWith("[TASK_ID: BPA_RUST]")).Status = "running";
            File.WriteAllText(MessageQueueStore.HistoryFilePath, new JavaScriptSerializer().Serialize(previous));
            q = new MessageQueueStore();
            Check(q.GetHistorySnapshot().Single(h => h.Text.StartsWith("[TASK_ID: BPA_RUST]")).Status == "done", "old build reconciliation");
            Check(q.GetHistorySnapshot().Count(h => h.Status == "running") == 3, "unchanged in-flight history");
            Check(q.GetLatestPushedCommit() == "b1dbd2f", "last receipt after parallel restart");
            // A different DAG, with a smaller limit, cannot resume into a seventh or conflicting job.
            File.WriteAllText(MessageQueueStore.InboxFilePath, "{\"MaxParallel\":3}");
            q.IngestInbox();
            var parked = q.GetInFlightSnapshot().First();
            Action<string> apply = action => {
                File.WriteAllText(MessageQueueStore.InboxFilePath, new JavaScriptSerializer().Serialize(
                    new { WaitChange = new { Id = parked.Id, TaskKey = parked.TaskKey, Action = action } }));
                q.IngestInbox();
            };
            apply("EXTERNAL");
            Check(q.InFlightCount == 2, "park in smaller pool");
            Check(q.HasEvidenceTask(parked.TaskKey) && !q.HasEvidenceTask("NO_SUCH_TASK"),
                "parked task can receive evidence without a slot");
            Send(q, "SENSOR_207");
            apply("RESUME");
            Check(q.InFlightCount == 3 && !q.GetInFlightSummary().Contains(parked.TaskKey), "no capacity to resume");
            Check(q.CompleteInFlightByReceipt("3df44a1","SENSOR_207","") == "SENSOR_207", "new slot complete");
            Check(!q.HasEvidenceTask("SENSOR_207"), "completed task has no further evidence to send");
            apply("RESUME");
            Check(q.InFlightCount == 3 && q.GetInFlightSummary().Contains(parked.TaskKey), "resume when available");
            Check(!Directory.Exists(Path.Combine(AppConfig.DataDir, "WebView2Data")), "isolated");
            Console.WriteLine("Test queue: " + AppConfig.DataDir);

            // Run the exact injected helper from the built exe without creating a form.
            Assembly.LoadFrom(Path.GetFullPath("lib/Microsoft.Web.WebView2.Core.dll"));
            Assembly.LoadFrom(Path.GetFullPath("lib/Microsoft.Web.WebView2.WinForms.dll"));
            Assembly app = Assembly.Load(File.ReadAllBytes(args[0]));
            var type = app.GetType("DotFloatChat.ChatForm", true);
            var headers = (System.Text.RegularExpressions.Regex)type.GetField("LocalResultHeader",
                BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            var objectId = new string('b', 40);
            var detailBatch = headers.Matches("LOCALRESULT1 A " + objectId + " FAIL\nLOCALDETAIL1 A "
                + objectId + " measurements\nLOCALDETAIL1 A " + objectId + " measurements\n"
                + "LOCALREADY1 A " + objectId + " resumed\nLOCALDETAIL1 A abc invalid");
            Check(detailBatch.Count == 4 && detailBatch[0].Groups[1].Value != detailBatch[1].Groups[1].Value
                && detailBatch[1].Groups[1].Value == detailBatch[2].Groups[1].Value
                && detailBatch[2].Groups[1].Value != detailBatch[3].Groups[1].Value,
                "separate result, detail and ready notifications, deduplicate by type/task/object");
            var detailPages = headers.Matches("LOCALDETAIL1 A " + objectId + " part=1/2 x\nLOCALDETAIL1 A "
                + objectId + " part=2/2 y\nLOCALDETAIL1 A " + objectId + " part=2/2 y");
            Check(detailPages.Count == 3 && detailPages[0].Groups[1].Value != detailPages[1].Groups[1].Value
                && detailPages[1].Groups[1].Value == detailPages[2].Groups[1].Value,
                "different evidence pages trigger delivery, same page is deduplicated");
            var supplement = type.GetMethod("PendingSupplement", BindingFlags.Static | BindingFlags.NonPublic);
            var forwarded = new System.Collections.Generic.HashSet<string> { detailBatch[0].Groups[1].Value };
            Func<string,bool> current = key => key == "A";
            Func<string,double,double,bool,bool,string> due = (text,quiet,since,streaming,reset) =>
                (string)supplement.Invoke(null,new object[]{text,forwarded,current,quiet,since,streaming,reset});
            var p1 = detailPages[0].Value + "x end=1234567890abcdef";
            var p2 = detailPages[1].Value + "y end=abcdef1234567890";
            var batch = "rules\r\n" + p1 + "\r\n" + p1 + "\n" + p2 + "\n" + p1.Replace(" A "," OLD ");
            Check(due(batch,4,700,false,false)=="" && due(batch,30,9,false,false)=="" &&
                due(batch,100,100,true,false)=="", "respect quiet period, send spacing and streaming");
            Check(due(batch,5,10,false,false)==p1+"\n"+p2, "both new pages immediately after primary result");
            Check(due(batch,8,13,false,false)==p1+"\n"+p2, "failed dispatch remains retryable");
            forwarded.Add(detailPages[0].Groups[1].Value);
            Check(due(batch,10,15,false,false)==p2, "skip page already dispatched");
            forwarded.Add(detailPages[1].Groups[1].Value);
            Check(due(batch,100,900,false,false)=="", "no repeat at the resource interval");
            var setup = "LOCALRULES1 abc\n【本机计算 LOCAL-SETUP-12345678】";
            Check(due(setup,6,10,false,true)==setup && due(setup,6,10,false,false)=="",
                "an explicit reset carries the whole setup once");
            var left = new string('l',80);
            var right = new string('r',80);
            q.AppendChatMirror("user",left + p1 + right,"");
            q.AppendChatMirror("user",left + p2 + right,"");
            q.AppendChatMirror("user",left + p2 + right,"");
            Check(File.ReadAllLines(MessageQueueStore.ChatMirrorJsonlPath).Count(line => line.Contains(left))==2,
                "same-length evidence with identical edges survives mirror deduplication");
            var classify = type.GetMethod("DetectHardExternalBlocker",BindingFlags.Static|BindingFlags.NonPublic);
            foreach (var text in new [] {
                "授权连接器已成功发出 5 单。如果你完成登录，我再用 gh auth status 核实。",
                "可以在云端检查 gh auth login", "GH AUTH STATUS", "gh auth status 已通过", "DOTOK1\nCLI 未登录，已改用授权连接器。" })
                Check(String.IsNullOrEmpty((string)classify.Invoke(null,new object[]{text})), "auth advice cannot pause "+text);
            foreach (var text in new [] {"BLOCKED: [ENV] gh auth login","BLOCKED: gh auth","gh auth login failed",
                "authentication failed", "HTTP 403", "permission denied", "no space left"})
                Check(!String.IsNullOrEmpty((string)classify.Invoke(null,new object[]{text})), "hard failure still pauses "+text);
            var helper = type.GetMethod("BuildHelperScript", BindingFlags.Static | BindingFlags.NonPublic);
            File.WriteAllText(args[1], (string)helper.Invoke(null, new object[] { false, 34 }));

            // No UI handles or WebView. A stale heartbeat cannot confirm the
            // following local batch, even though the logical IDs are shared.
            var host = System.Runtime.Serialization.FormatterServices.GetUninitializedObject(type);
            GC.SuppressFinalize(host);
            const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
            var blocked=type.GetField("_blockedForCurrentSend",members);
            var attentionField=type.GetField("_needsAttention",members);
            blocked.SetValue(host,true);
            attentionField.SetValue(host,true);
            type.GetMethod("OnQueueResumed",members).Invoke(host,new object[]{null,EventArgs.Empty});
            Check(!(bool)blocked.GetValue(host) && !(bool)attentionField.GetValue(host), "resume clears sender gate and attention");
            var sending = type.GetField("_isQueueSending", members);
            var token = type.GetField("_sendAttemptId", members);
            sending.SetValue(host, true);
            token.SetValue(host, "new");
            type.GetField("_sendingMessageId", members).SetValue(host, "__progress_heartbeat__");
            var receive = type.GetMethod("HandleQueueSendResult", members);
            receive.Invoke(host, new object[] { "old", true, "OK" });
            Check((bool)sending.GetValue(host) && (string)token.GetValue(host) == "new", "late callback");
            receive.Invoke(host, new object[] { "new", false, "USER_TYPING" });
            Check(!(bool)sending.GetValue(host) && token.GetValue(host) == null, "draft releases sender");
            Check((DateTime)type.GetField("_draftBlockedSinceUtc", members).GetValue(host) != DateTime.MinValue,
                "blocked draft is tracked");
            Console.WriteLine("Receipt, queue and sender checks passed: " + checks);
        }
    }
}
