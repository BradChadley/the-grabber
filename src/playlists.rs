use crate::{
    engine::{Entry, Page},
    state::*,
};
use serde::{Deserialize, Serialize};
use serde_json::Value;
use sha2::{Digest, Sha256};
use std::{
    collections::{BTreeMap, BTreeSet},
    fs,
    path::Path,
};

#[derive(Clone, Default, Deserialize, Serialize)]
#[serde(default)]
pub struct History {
    pub downloaded: BTreeMap<String, BTreeSet<String>>,
    pub new_only: BTreeSet<String>,
    pub folders: BTreeMap<String, String>,
}
#[derive(Clone, Default, Deserialize, Serialize)]
#[serde(default)]
pub struct Selection {
    pub list: String,
    pub ids: Option<BTreeSet<String>>,
    pub complete: BTreeSet<String>,
    pub positions_only: bool,
}
fn strings(v: &Value) -> impl Iterator<Item = &str> {
    v.as_array()
        .into_iter()
        .flatten()
        .filter_map(|s| s.as_str())
        .filter(|s| !s.is_empty())
}
fn stem(key: &str) -> String {
    Sha256::digest(key.as_bytes())[..16]
        .iter()
        .map(|n| format!("{n:02x}"))
        .collect()
}
fn folder_key(id: &str, dir: &str) -> String {
    stem(&format!(
        "{id}|{}",
        dir.replace('/', "\\").trim_end_matches('\\').to_lowercase()
    ))
}
impl Selection {
    pub fn from(r: &Value) -> Option<Self> {
        if r["Playlist"] != true {
            return None;
        }
        let mut complete: BTreeSet<_> = strings(&r["Got"]).map(str::to_owned).collect();
        for field in ["Landed", "Lent"] {
            for s in strings(&r[field]) {
                if let Some((id, _)) = s.split_once('\t') {
                    complete.insert(id.to_owned());
                }
            }
        }
        let ids = r["Ids"]
            .as_array()
            .map(|_| strings(&r["Ids"]).map(str::to_owned).collect());
        Some(Self {
            list: r["ListId"].as_str().unwrap_or_default().to_owned(),
            positions_only: ids.is_none() && r["Items"].as_str().is_some_and(|s| !s.is_empty()),
            ids,
            complete,
        })
    }
    pub fn apply(&self, p: &mut Page, h: &History) -> Result<String, String> {
        if !p.list || !self.list.is_empty() && self.list != p.list_id {
            return Err(
                "The link no longer matches the saved playlist. Nothing was queued.".into(),
            );
        }
        let mut selected = 0;
        for e in &mut p.entries {
            e.selected = !self.positions_only
                && !e.video_id.is_empty()
                && self
                    .ids
                    .as_ref()
                    .is_none_or(|ids| ids.contains(&e.video_id))
                && !self.complete.contains(&e.video_id)
                && !h.has(e);
            selected += usize::from(e.selected);
        }
        if self.positions_only {
            return Ok("Only positions were saved. Choose the videos again to avoid picking the wrong ones.".into());
        }
        let missing = self
            .ids
            .iter()
            .flatten()
            .filter(|id| {
                !self.complete.contains(*id)
                    && !h
                        .downloaded
                        .get(&self.list)
                        .is_some_and(|d| d.contains(*id))
                    && !p.entries.iter().any(|e| e.video_id == **id)
            })
            .count();
        Ok(format!(
            "Restored {selected} remaining selections · {missing} unavailable. Review before downloading."
        ))
    }
}
impl History {
    pub fn has(&self, e: &Entry) -> bool {
        self.downloaded
            .get(&e.list_id)
            .is_some_and(|s| s.contains(&e.video_id))
    }
    pub fn note(&mut self, list: &str, id: &str) {
        if !list.is_empty() && !id.is_empty() {
            self.downloaded
                .entry(list.into())
                .or_default()
                .insert(id.into());
        }
    }
    pub fn folder(&self, list: &str, root: &str) -> Option<&str> {
        let p = self.folders.get(&folder_key(list, root))?;
        let path = Path::new(p);
        if !path.is_absolute() || p.starts_with(r"\\") || !path.is_dir() {
            return None;
        }
        let root = Path::new(root).canonicalize().ok()?;
        path.canonicalize().ok()?.starts_with(root).then_some(p)
    }
    pub fn remember(&mut self, list: &str, root: &str, folder: &str) {
        if !list.is_empty() {
            self.folders.insert(folder_key(list, root), folder.into());
        }
    }
    pub fn load(&mut self, dir: &Path, v: &Value, follows: &mut [Follow]) -> Result<usize, String> {
        self.new_only
            .extend(strings(&v["NewOnly"]).map(str::to_owned));
        let mut seen = BTreeMap::new();
        let mut count = 0;
        if dir.is_dir() {
            for f in fs::read_dir(dir).map_err(|e| e.to_string())? {
                let f = f.map_err(|e| e.to_string())?;
                if !f.file_type().is_ok_and(|t| t.is_file()) {
                    continue;
                }
                let p = f.path();
                let Some(key) = p.file_stem().and_then(|s| s.to_str()) else {
                    continue;
                };
                if key.len() != 32 || !key.bytes().all(|c| c.is_ascii_hexdigit()) {
                    continue;
                }
                match p.extension().and_then(|s| s.to_str()) {
                    Some("txt") => {
                        let text = fs::read_to_string(&p).map_err(|e| e.to_string())?;
                        let mut lines = text.trim_start_matches('\u{feff}').lines();
                        let Some(list) = lines.next().and_then(|s| s.strip_prefix("# ")) else {
                            continue;
                        };
                        if stem(list) != key {
                            continue;
                        }
                        let ids = lines
                            .map(str::trim)
                            .filter(|s| !s.is_empty() && !s.starts_with('#'))
                            .map(str::to_owned);
                        if let Some(id) = list.strip_prefix("seen|") {
                            seen.insert(id.to_owned(), ids.collect::<BTreeSet<_>>());
                        } else {
                            self.downloaded
                                .entry(list.to_owned())
                                .or_default()
                                .extend(ids);
                            count += 1
                        }
                    }
                    Some("folder") => {
                        let path = fs::read_to_string(p.clone()).map_err(|e| e.to_string())?;
                        self.folders
                            .entry(key.to_owned())
                            .or_insert_with(|| path.trim().to_string());
                    }
                    _ => {}
                }
            }
        }
        for f in follows {
            if !f.seen.iter().any(|id| id == "__baseline__") {
                continue;
            }
            let Some(src) = v["Follows"]
                .as_array()
                .and_then(|a| a.iter().find(|x| x["Url"] == f.url))
            else {
                continue;
            };
            let id = src["ListId"].as_str().unwrap_or_default();
            f.list_id = id.into();
            if let Some(ids) = seen.get(id) {
                f.seen = ids.iter().map(|s| format!("id:{s}")).collect();
            }
            if let Some(folder) = self.folder(id, &f.options.dir) {
                f.options.dir = folder.into();
            } else {
                f.options = crate::controller::playlist_options(f.options.clone(), &f.title);
            }
        }
        Ok(count)
    }
}
impl Follow {
    pub fn fresh(&mut self, p: Page, history: &History) -> Result<Vec<Entry>, String> {
        if !p.list || (!self.list_id.is_empty() && p.list_id != self.list_id) {
            return Err(
                "The saved list identity changed. Check its link before following again.".into(),
            );
        }
        if self.list_id.is_empty() {
            self.list_id = p.list_id.clone()
        }
        let baseline = self.seen.iter().any(|id| id == "__baseline__");
        let mut known: BTreeSet<_> = self
            .seen
            .iter()
            .filter(|s| *s != "__baseline__")
            .cloned()
            .collect();
        let mut fresh = vec![];
        for e in p.entries {
            if e.video_id.is_empty() {
                continue;
            }
            let id = format!("id:{}", e.video_id);
            if known.contains(&e.key) || !known.insert(id) || baseline || history.has(&e) {
                continue;
            }
            fresh.push(e);
        }
        self.seen = known.into_iter().collect();
        Ok(fresh)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;
    fn e(id: &str) -> Entry {
        Entry {
            video_id: id.into(),
            list_id: "Test-L".into(),
            key: format!("Test-{id}"),
            ..Default::default()
        }
    }
    fn page() -> Page {
        Page {
            list: true,
            list_id: "Test-L".into(),
            entries: vec![e("Z"), e("C"), e("A"), e("B")],
            ..Default::default()
        }
    }
    #[test]
    fn migration() {
        let d = tempfile::tempdir().unwrap();
        let dir = d.path();
        let target = dir.join("kept");
        fs::create_dir(&target).unwrap();
        let root = dir.to_str().unwrap();
        for (id, rows) in [("Test-L", "A\nB"), ("seen|Test-L", "A\nB\nC")] {
            fs::write(
                dir.join(format!("{}.txt", stem(id))),
                format!("# {id}\n{rows}\n"),
            )
            .unwrap();
        }
        fs::write(
            dir.join(format!("{}.folder", folder_key("Test-L", root))),
            target.to_str().unwrap(),
        )
        .unwrap();
        let v = json!({"Items":[],"NewOnly":["Test-L"],"Follows":[{"ListId":"Test-L","Url":"https://example.org/list","Dir":root}]});
        let mut lib = Library::default();
        lib.import(&v).unwrap();
        lib.history.load(dir, &v, &mut lib.follows).unwrap();
        assert_eq!(lib.history.downloaded["Test-L"].len(), 2);
        assert!(lib.history.new_only.contains("Test-L"));
        assert_eq!(Path::new(&lib.follows[0].options.dir), target);
        assert_eq!(
            lib.follows[0].fresh(page(), &lib.history).unwrap()[0].video_id,
            "Z"
        );
        assert!(
            lib.follows[0]
                .fresh(page(), &lib.history)
                .unwrap()
                .is_empty()
        );
        let mut other = e("A");
        other.list_id = "Test-other".into();
        assert!(!lib.history.has(&other));
    }
    #[test]
    fn stable_selection() {
        let s=Selection::from(&json!({"Playlist":true,"ListId":"Test-L","Ids":["A","B","C","gone"],"Got":["A"],"Landed":["B\told.mp4"]})).unwrap();
        let mut p = page();
        let msg = s.apply(&mut p, &History::default()).unwrap();
        assert!(msg.contains("1 unavailable"));
        assert_eq!(
            p.entries
                .iter()
                .filter(|e| e.selected)
                .map(|e| e.video_id.as_str())
                .collect::<Vec<_>>(),
            ["C"]
        );
        p.list_id = "another".into();
        assert!(s.apply(&mut p, &History::default()).is_err())
    }
    #[test]
    fn no_positional_guess() {
        let mut p = page();
        let s = Selection::from(&json!({"Playlist":true,"Items":"1-2"})).unwrap();
        s.apply(&mut p, &History::default()).unwrap();
        assert!(!p.entries.iter().any(|e| e.selected));
    }
}
