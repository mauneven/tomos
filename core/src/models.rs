use serde::{Deserialize, Serialize};

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "lowercase")]
pub enum BookFormat {
    Epub,
    Pdf,
    Cbz,
}

impl BookFormat {
    pub fn from_extension(ext: &str) -> Option<Self> {
        match ext.trim().to_ascii_lowercase().as_str() {
            "epub" => Some(Self::Epub),
            "pdf" => Some(Self::Pdf),
            "cbz" => Some(Self::Cbz),
            _ => None,
        }
    }

    pub fn as_str(&self) -> &'static str {
        match self {
            Self::Epub => "epub",
            Self::Pdf => "pdf",
            Self::Cbz => "cbz",
        }
    }
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct BookEntry {
    pub id: String,
    pub file_path: String,
    pub format: BookFormat,
    pub title: String,
    pub author: String,
    #[serde(default)]
    pub publisher: String,
    #[serde(default)]
    pub language: String,
    #[serde(default)]
    pub description: String,
    #[serde(default)]
    pub cover_path: Option<String>,
    #[serde(default)]
    pub total_units: usize,
    #[serde(default)]
    pub current_unit: usize,
    #[serde(default)]
    pub current_progress: f64,
    #[serde(default)]
    pub scroll_ratio: f64,
    #[serde(default)]
    pub scroll_offset: f64,
    #[serde(default = "default_reader_zoom")]
    pub reader_zoom: f64,
    #[serde(default)]
    pub file_size_bytes: u64,
    #[serde(default)]
    pub added_at_unix: i64,
    #[serde(default)]
    pub last_read_unix: i64,
    #[serde(default)]
    pub is_favorite: bool,
    #[serde(default)]
    pub is_finished: bool,
    #[serde(default)]
    pub reading_seconds: u64,
    #[serde(default)]
    pub collections: Vec<String>,
    #[serde(default)]
    pub series: String,
    #[serde(default)]
    pub series_index: Option<f64>,
    #[serde(default)]
    pub rating: u8,
    #[serde(default)]
    pub tags: Vec<String>,
}

fn default_reader_zoom() -> f64 {
    1.0
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct TocItem {
    pub title: String,
    pub chapter_index: usize,
    pub level: usize,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct ChapterBlock {
    pub kind: String, // "h1" | "h2" | "h3" | "p" | "quote" | "code" | "hr" | "image"
    pub text: String,
    #[serde(default)]
    pub image_path: Option<String>,
    pub paragraph_index: usize,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct ChapterContent {
    pub chapter_index: usize,
    pub title: String,
    pub total_chapters: usize,
    pub blocks: Vec<ChapterBlock>,
    pub word_count: usize,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct SearchMatch {
    pub chapter_index: usize,
    pub chapter_title: String,
    pub paragraph_index: usize,
    pub snippet: String,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct Bookmark {
    pub id: String,
    pub book_id: String,
    pub unit_index: usize,
    #[serde(default)]
    pub scroll_ratio: f64,
    pub label: String,
    pub created_at_unix: i64,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct Highlight {
    pub id: String,
    pub book_id: String,
    pub unit_index: usize,
    pub paragraph_index: usize,
    pub quote: String,
    #[serde(default)]
    pub note: String,
    #[serde(default = "default_highlight_color")]
    pub color: String, // "yellow" | "mint" | "sky" | "rose"
    pub created_at_unix: i64,
}

fn default_highlight_color() -> String {
    "yellow".to_string()
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct Collection {
    pub id: String,
    pub name: String,
    pub created_at_unix: i64,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct LibraryState {
    #[serde(default = "default_schema_version")]
    pub schema_version: u32,
    #[serde(default)]
    pub books: Vec<BookEntry>,
    #[serde(default)]
    pub bookmarks: Vec<Bookmark>,
    #[serde(default)]
    pub highlights: Vec<Highlight>,
    #[serde(default)]
    pub collections: Vec<Collection>,
    #[serde(default)]
    pub watched_folders: Vec<String>,
}

fn default_schema_version() -> u32 {
    1
}

impl Default for LibraryState {
    fn default() -> Self {
        Self {
            schema_version: 1,
            books: Vec::new(),
            bookmarks: Vec::new(),
            highlights: Vec::new(),
            collections: Vec::new(),
            watched_folders: Vec::new(),
        }
    }
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct ImportFolderResult {
    pub imported: Vec<BookEntry>,
    pub skipped_existing: usize,
    pub failed: usize,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct CbzPageInfo {
    pub page_index: usize,
    pub total_pages: usize,
    pub image_path: String,
    pub page_name: String,
}
