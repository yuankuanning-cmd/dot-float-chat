//! Publish the second row into DotFloatChat's own notch. No desktop overlay.
use super::*;
fn short_target(job: &Value) -> String {
    let t = job["target"].as_str().unwrap_or("");
    let config = wire::profile();
    let label = config
        .labels
        .get(t)
        .map(|s| s.as_str())
        .or_else(|| t.split_once('/').map(|(_, name)| name))
        .or_else(|| config.package(t).map(|p| p.title.as_str()))
        .unwrap_or(t);
    label.chars().take(14).collect()
}
fn stamp(t: u64) -> String {
    format!("{:02}:{:02}", t / 60, t % 60)
}
fn read(root: &Path, id: &str) -> Value {
    if !wire::oid(id) {
        return Value::Null;
    }
    let folder = root.join("evidence").join(id);
    serde_json::from_slice::<Value>(&fs::read(folder.join("spec.json")).unwrap_or_default())
        .ok()
        .and_then(|mut v| v.get_mut("job").map(Value::take))
        .unwrap_or_default()
}
pub fn render(root: &Path, js: &Value) -> Value {
    let mut rows = Vec::new();
    let tm = now();
    let mut current = vec![];
    if let Some(arr) = js["active"].as_array() {
        for item in arr {
            let key = item["task"].as_str().unwrap_or("");
            let id = item["id"].as_str().unwrap_or("");
            let n = item["slot"].as_u64().unwrap_or(0);
            let elapsed = tm.saturating_sub(item["started"].as_u64().unwrap_or(tm));
            let phase = match item["phase"].as_str() {
                _ if item["linking"] == true => "链接",
                Some("compile") => "编译",
                Some("fast") => "快编",
                Some("check") => "快检",
                Some("verify") => "核对缓存",
                Some("test") => "测试",
                Some("prepare") => "准备",
                Some("fetch") => "接收",
                _ => "收尾",
            };
            let name = short_target(&read(root, id));
            let title = if name.is_empty() {
                key.to_owned()
            } else {
                name.clone()
            };
            current.push((
                n,
                format!("{phase} {} · {title}", stamp(elapsed)),
                format!("{n:02}    {key}   {name}    {phase}  {}", stamp(elapsed)),
            ));
        }
    }
    current.sort_by_key(|x| x.0);
    let count = current.len();
    let sent = js["delivered"].as_u64().unwrap_or(0);
    let ack = js["ack"].as_u64().unwrap_or(0);
    let waiting = js["waiting"].as_u64().unwrap_or(0);
    let queue = js["queued"].as_u64().unwrap_or(0);
    let mut line = if count == 0 {
        if js["resource"] == "paused" {
            "本地 · 已暂停".into()
        } else if js["resource"] == "resource" && queue > 0 {
            "本地 · 等待资源".into()
        } else if waiting != 0 {
            format!("本地 · {waiting} 份待回传")
        } else if js["demand"]["state"] == "blocked" {
            "本地 · 云端发单受阻".into()
        } else if js["demand"]["state"] == "pending" {
            "本地 · 待提醒 Dot 发单".into()
        } else if js["demand"]["state"] == "sent" {
            "本地 · 已提醒 Dot 发单".into()
        } else {
            "本地 · 等待任务".into()
        }
    } else {
        format!("本地 {count} 路 · {}", current[(tm / 5) as usize % count].1)
    };
    rows.push(format!(
        "CPU {}%    可用内存 {:.1} GiB    工作盘 {} GiB",
        js["cpu_pct"].as_u64().unwrap_or(0),
        js["available_mib"].as_u64().unwrap_or(0) as f64 / 1024.,
        js["free_d_mib"].as_u64().unwrap_or(0) / 1024
    ));
    rows.push(format!(
        "待回传 {waiting}      已发 {sent}      Dot 已确认 {ack}"
    ));
    if let Some(n) = js["detail_pending"].as_u64().filter(|n| *n > 0) {
        rows.push(format!("补充数据待发 {n} 份"));
    }
    if let Some(budget) = js["memory"]["available_for_jobs_mib"].as_u64() {
        let why = match js["hold_reason"].as_str() {
            Some("cpu") => "等待 CPU",
            Some("memory") => "等待内存",
            Some("commit") => "等待系统提交额度",
            Some("disk") => "等待磁盘",
            Some("spacing") => "编译错峰",
            Some("cache") => "等待缓存清理",
            Some("same_build") => "等待同源编译",
            Some("paused") => "暂停",
            Some("local_hold") => "本地暂停接新任务",
            Some("policy") => "请核对项目与并发设置",
            _ => "调度就绪",
        };
        let request = js["memory"]["min_request_mib"].as_u64();
        let detail = if queue == 0 {
            String::new()
        } else if let Some(mib) = request {
            format!(" · {why} · 需 {:.1} GiB", mib as f64 / 1024.)
        } else {
            format!(" · {why}")
        };
        rows.push(format!("可调度 {:.1} GiB{detail}", budget as f64 / 1024.));
        let m = &js["memory"];
        if let (Some(reserve), Some(growth)) = (m["reserve_mib"].as_u64(), m["growth_mib"].as_u64())
        {
            let credit = m["tail_credit_mib"].as_u64().unwrap_or(0);
            let note = if credit >= 102 {
                format!(" · 已释放 {:.1}", credit as f64 / 1024.)
            } else {
                String::new()
            };
            rows.push(format!(
                "预留 {:.1} · 待增长 {:.1}{note} GiB",
                reserve as f64 / 1024.,
                growth as f64 / 1024.
            ));
        }
    }
    if let Some(reason) = js["demand"]["blocked"].as_str().filter(|s| !s.is_empty()) {
        rows.push(format!("Dot 报告    {reason}"));
    }
    let partial = &js["last_partial_push"];
    if let (Some(key), Some(hash)) = (partial["task"].as_str(), partial["commit"].as_str()) {
        let files = partial["files"]
            .as_u64()
            .map(|v| format!(" · {v} 个文件"))
            .unwrap_or_default();
        rows.push(format!(
            "子项推送    {key}    {}{files}",
            hash.chars().take(8).collect::<String>()
        ));
    }
    let audit = optimize::read(&root.join("runtime/patrol.json"));
    if let Some(issues) = audit["issues"].as_array().filter(|a| !a.is_empty()) {
        line.push_str(" · 巡检异常");
        rows.push(
            issues
                .iter()
                .filter_map(|v| v.as_str())
                .collect::<Vec<_>>()
                .join("、"),
        );
        let advice = root.join("runtime/advice.txt");
        if audit["reported"] == true
            && advice
                .metadata()
                .ok()
                .and_then(|m| m.modified().ok())
                .and_then(|t| t.duration_since(UNIX_EPOCH).ok())
                .is_some_and(|t| t.as_secs() >= audit["last_call"].as_u64().unwrap_or(u64::MAX))
        {
            if let Ok(text) = fs::read_to_string(advice) {
                rows.push(diagnostics::clean(&text, 80));
            }
        }
    }
    if let Some(parked) = js["parked"].as_array().filter(|a| !a.is_empty()) {
        rows.push(format!(
            "等外部证据    {}",
            parked
                .iter()
                .filter_map(|v| v.as_str())
                .collect::<Vec<_>>()
                .join("、")
        ));
    }
    if count > 0 {
        // The desktop can draw at most 14 detail rows, including the result.
        let per_page = (13usize.saturating_sub(rows.len())).clamp(1, 10);
        let start = (tm / 8) as usize % count.div_ceil(per_page) * per_page;
        rows.extend(current.into_iter().skip(start).take(per_page).map(|x| x.2));
    }
    if let Some(j) = js["last"].as_array().and_then(|l| l.first()) {
        let note = if j["ack"].as_u64().unwrap_or(0) > 0 {
            "Dot 已确认"
        } else if j["sent"].as_u64().unwrap_or(0) > 0 {
            "已发"
        } else {
            "待回传"
        };
        let label = match j["outcome"].as_str() {
            Some("pass") => "通过",
            Some("fast_ok") => "快速验证通过",
            Some("fail") => "未通过",
            Some("superseded") => "已过期",
            _ => "异常",
        };
        let id = j["id"]
            .as_str()
            .unwrap_or("")
            .chars()
            .take(8)
            .collect::<String>();
        rows.push(format!(
            "最近    {}    {id}    {label} · {note}",
            j["key"].as_str().unwrap_or("")
        ));
    }
    json!({"Title":line,"Busy":count>0,"Primary":format!("{queue} 排队"),"Secondary":format!("✓ {ack}"),"Details":rows,
        "LastPartialPush":partial,"Demand":js["demand"],"Updated":js["updated"]})
}
pub fn publish(root: &Path, dir: &Path, status: &Value) -> Result<()> {
    save(
        &dir.join("auxiliary.json"),
        &serde_json::to_vec(&render(root, status))?,
    )
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn show_remaining_growth_budget() {
        let data = render(
            home(),
            &json!({"queued":6,"hold_reason":"memory",
            "memory":{"available_for_jobs_mib":6400,"min_request_mib":9216}}),
        );
        assert!(data["Details"].as_array().unwrap().iter().any(|s| s
            .as_str()
            .is_some_and(|s| s.contains("等待内存") && s.contains("9.0 GiB"))));
    }
    #[test]
    fn adaptive_budget_explains_pool_and_keeps_results_visible() {
        let a = (1..=14)
            .map(|n| json!({"slot":n,"task":"T","phase":"compile","linking":true}))
            .collect::<Vec<_>>();
        let view = render(
            home(),
            &json!({"active":a,"queued":1,"hold_reason":"spacing",
            "memory":{"available_for_jobs_mib":12497,"min_request_mib":11264,
                "reserve_mib":8192,"growth_mib":19588,"tail_credit_mib":7509},
            "last":[{"key":"finished","ack":1}]}),
        );
        let details = view["Details"].as_array().unwrap();
        assert!(details.len() <= 14);
        assert!(details.last().unwrap().as_str().unwrap().contains("已确认"));
        let text = view.to_string();
        for token in [
            "编译错峰",
            "12.2 GiB",
            "链接",
            "预留 8.0",
            "待增长 19.1",
            "已释放 7.3",
        ] {
            assert!(text.contains(token), "{text}");
        }
    }
    #[test]
    fn adaptive_row() {
        let a = (1..=9)
            .map(|n| json!({"slot":n,"task":"X","phase":"compile","started":now()}))
            .collect::<Vec<_>>();
        let r = render(
            home(),
            &json!({"active":a,"queued":3,"ack":1,"delivered":2}),
        );
        assert!(r["Title"].as_str().unwrap().starts_with("本地 9 路"));
        assert_eq!(r["Primary"], "3 排队");
        assert_eq!(r["Details"].as_array().unwrap().len(), 11);
    }
}
