//! Core 2026 pure-Rust KeyKey IME runtime and per-session state machine.
//!
//! Replaces legacy `OpenVanilla`, `PlainVanilla`, `Manjusri`, `Formosa`, `OVIMMandarin`,
//! `OVIMGeneric`, `OVAF*`, and `OVOF*` with a memory-safe, zero-dependency Rust engine.

use std::collections::{BTreeMap, HashSet};
use std::fs;
use std::path::{Path, PathBuf};
use std::sync::{Arc, Mutex};

use crate::cantonese::{
    self, CantoneseCandidateChoice, CantoneseScheme, SmartCantoneseComposer,
};
use crate::cin::{CinTable, UiLocale};
use crate::klm::LexiconStore;
use crate::mandarin::{BopomofoReadingBuffer, BopomofoSyllable, KeyboardLayout};
use crate::plist::{parse_plist_str, PlistFile, PlistValue};
use crate::user_db::{self, UserLearningCache};
use crate::viterbi::{CandidateChoice, SmartMandarinComposer};
use crate::win_ffi;

pub const LOADER_IDENTIFIER: &str = "com.keykeywin.KeyKey";
pub const LOADER_NAME: &str = "KeyKey";
pub const DEFAULT_PRIMARY_INPUT_METHOD: &str = "SmartCantonese";
pub const SIMPLIFIED_FILTER_ID: &str = "ChineseCharacterConvertor-TC2SC";
pub const ASSOC_FILTER_ID: &str = "AssociatedPhrase";
pub const BOPOMOFO_CORRECTION_FILTER_ID: &str = "BopomofoCorrection";

// Key codes matching OVKeyCode for 100% API compatibility.
pub const KEY_HOME: u32 = 1;
pub const KEY_END: u32 = 4;
pub const KEY_BACKSPACE: u32 = 8;
pub const KEY_TAB: u32 = 9;
pub const KEY_PAGE_UP: u32 = 11;
pub const KEY_PAGE_DOWN: u32 = 12;
pub const KEY_RETURN: u32 = 13;
pub const KEY_ESC: u32 = 27;
pub const KEY_LEFT: u32 = 28;
pub const KEY_RIGHT: u32 = 29;
pub const KEY_UP: u32 = 30;
pub const KEY_DOWN: u32 = 31;
pub const KEY_SPACE: u32 = 32;
pub const KEY_DELETE: u32 = 127;

// Modifier masks matching OVKeyMask.
pub const MOD_ALT: u32 = 0x0001;
pub const MOD_OPT: u32 = 0x0002;
pub const MOD_CTRL: u32 = 0x0004;
pub const MOD_SHIFT: u32 = 0x0008;
pub const MOD_NUMLOCK: u32 = 0x0020;
pub const MOD_CAPSLOCK: u32 = 0x0040;
pub const MOD_DIRECT_TEXT: u32 = 0x0080;

const CONFIG_POLL_INTERVAL_MS: u64 = 250;

#[derive(Debug, Clone)]
pub struct AppearanceSettings {
    pub horizontal_candidate_panel: bool,
    pub theme_mode: String,
    pub candidate_font_size: i32,
    pub show_notify_window: bool,
    pub ignore_shift_toggle: bool,
    pub caps_lock_alphanumeric: bool,
    pub initial_input_mode: String,
    pub chinese_converter_toggle_key: String,
    pub ui_language: String,
    pub toggle_im_with_ctrl_backslash: bool,
    pub repeat_last_commit_text_key: String,
    pub one_key_trigger: String,
    pub play_sound_on_typing_error: bool,
    pub show_floating_bar: bool,
    pub floating_bar_mini_mode: bool,
    pub floating_bar_pos_x: i32,
    pub floating_bar_pos_y: i32,
    pub transparent_status_bar: bool,
    pub use_floating_input_buffer: bool,
    pub keyboard_follow_cursor: bool,
    pub highlight_color: String,
    pub background_color: String,
    pub text_color: String,
    pub last_symbol_table_page: i32,
}

impl Default for AppearanceSettings {
    fn default() -> Self {
        Self {
            horizontal_candidate_panel: false,
            theme_mode: "Auto".to_string(),
            candidate_font_size: 14,
            show_notify_window: false,
            ignore_shift_toggle: false,
            caps_lock_alphanumeric: false,
            initial_input_mode: "Chinese".to_string(),
            chinese_converter_toggle_key: "s".to_string(),
            ui_language: "zh_HK".to_string(),
            toggle_im_with_ctrl_backslash: true,
            repeat_last_commit_text_key: "g".to_string(),
            one_key_trigger: String::new(),
            play_sound_on_typing_error: true,
            show_floating_bar: true,
            floating_bar_mini_mode: false,
            floating_bar_pos_x: -1,
            floating_bar_pos_y: -1,
            transparent_status_bar: false,
            use_floating_input_buffer: false,
            keyboard_follow_cursor: true,
            highlight_color: String::new(),
            background_color: String::new(),
            text_color: String::new(),
            last_symbol_table_page: 0,
        }
    }
}

#[derive(Debug, Clone)]
pub struct InputMethodInfo {
    pub identifier: String,
    pub localized_name: String,
    pub suppressed: bool,
}

#[derive(Debug, Clone)]
pub struct SymbolCategory {
    pub name: String,
    pub items: Vec<String>,
    pub labels: Vec<String>,
    pub is_button_list: bool,
}

#[derive(Debug, Clone, Default)]
pub struct StepSnapshot {
    pub handled: bool,
    pub state_changed: bool,
    pub beep: bool,
    pub committed_text: String,
    pub composing_text: String,
    pub cursor_index_utf16: usize,
    pub solid_highlight_ranges: Vec<(usize, usize)>,
    pub candidate_visible: bool,
    pub candidate_horizontal: bool,
    pub candidates: Vec<String>,
    pub all_candidates: Vec<String>,
    pub selection_keys: Vec<char>,
    pub highlighted_candidate_index: usize,
    pub current_page: usize,
    pub page_count: usize,
    pub candidates_per_page: usize,
    pub tool_tip_text: String,
    pub reading_range_utf16: (usize, usize),
    pub candidate_in_control: bool,
}

#[derive(Debug, Clone)]
struct SmartCantoneseConfig {
    scheme: CantoneseScheme,
    fuzzy_lazy_sounds: bool,
    enable_initial_abbreviations: bool,
    selection_keys: Vec<char>,
    buffer_size: usize,
    show_candidate_list_with_space: bool,
    clear_composing_text_with_esc: bool,
    move_cursor_after_selection: bool,
    cursor_at_end_of_target_block: bool,
    use_space_as_first_candidate: bool,
    shift_key_always_commit_uppercase: bool,
    use_dynamic_frequency: bool,
    allow_numeric_tone_input: bool,
}

impl Default for SmartCantoneseConfig {
    fn default() -> Self {
        Self {
            scheme: CantoneseScheme::Yale,
            fuzzy_lazy_sounds: false,
            enable_initial_abbreviations: false,
            selection_keys: "1234567890".chars().collect(),
            buffer_size: 15,
            show_candidate_list_with_space: false,
            clear_composing_text_with_esc: true,
            move_cursor_after_selection: false,
            cursor_at_end_of_target_block: false,
            use_space_as_first_candidate: false,
            shift_key_always_commit_uppercase: true,
            use_dynamic_frequency: true,
            allow_numeric_tone_input: false,
        }
    }
}

#[derive(Debug, Clone)]
struct SmartMandarinConfig {
    layout: KeyboardLayout,
    selection_keys: Vec<char>,
    buffer_size: usize,
    show_candidate_list_with_space: bool,
    clear_composing_text_with_esc: bool,
    move_cursor_after_selection: bool,
    cursor_at_end_of_target_block: bool,
    use_space_as_first_candidate: bool,
    shift_key_always_commit_uppercase: bool,
}

impl Default for SmartMandarinConfig {
    fn default() -> Self {
        Self {
            layout: KeyboardLayout::Standard,
            selection_keys: "123456789".chars().collect(),
            buffer_size: 15,
            show_candidate_list_with_space: false,
            clear_composing_text_with_esc: true,
            move_cursor_after_selection: false,
            cursor_at_end_of_target_block: false,
            use_space_as_first_candidate: false,
            shift_key_always_commit_uppercase: false,
        }
    }
}

#[derive(Debug, Clone)]
struct TraditionalMandarinConfig {
    layout: KeyboardLayout,
    selection_keys: Vec<char>,
    use_encoding: String,
}

impl Default for TraditionalMandarinConfig {
    fn default() -> Self {
        Self {
            layout: KeyboardLayout::Standard,
            selection_keys: "123456789".chars().collect(),
            use_encoding: String::new(),
        }
    }
}

#[derive(Debug, Clone)]
struct GenericImConfig {
    compose_while_typing: bool,
    clear_reading_on_error: bool,
    should_commit_at_max_radical_length: bool,
    use_dynamic_frequency: bool,
    match_one_char: Option<char>,
    match_zero_or_more_char: Option<char>,
    max_radical_length: usize,
    use_space_as_first_candidate: bool,
    send_first_with_space_one_page: bool,
    use_override_table: String,
    use_encoding: String,
}

impl GenericImConfig {
    fn defaults_for(module_id: &str) -> Self {
        let lower = module_id.to_ascii_lowercase();
        if lower == "generic-relaxhk-cin" {
            // Keith Li's personal RelaxHK Cantonese (鬆馳粵拼): live auto-compose + dynamic usage-frequency.
            Self {
                compose_while_typing: true,
                clear_reading_on_error: false,
                should_commit_at_max_radical_length: false,
                use_dynamic_frequency: true,
                match_one_char: Some('?'),
                match_zero_or_more_char: Some('*'),
                max_radical_length: 20,
                use_space_as_first_candidate: false,
                send_first_with_space_one_page: false,
                use_override_table: String::new(),
                use_encoding: String::new(),
            }
        } else if lower == "generic-simplex5-hk-cin" {
            // Hong Kong Quick 5 (速成五代): 2-key head+tail with default frequency learning.
            Self {
                compose_while_typing: false,
                clear_reading_on_error: true,
                should_commit_at_max_radical_length: true,
                use_dynamic_frequency: true,
                match_one_char: None,
                match_zero_or_more_char: None,
                max_radical_length: 2,
                use_space_as_first_candidate: false,
                send_first_with_space_one_page: false,
                use_override_table: String::new(),
                use_encoding: String::new(),
            }
        } else if lower == "generic-stroke5-cin" {
            // Hong Kong 5-Stroke (五筆畫): dual hspnz + wsadz keymaps, live prefix compose + frequency.
            Self {
                compose_while_typing: true,
                clear_reading_on_error: false,
                should_commit_at_max_radical_length: false,
                use_dynamic_frequency: true,
                match_one_char: Some('?'),
                match_zero_or_more_char: Some('*'),
                max_radical_length: 24,
                use_space_as_first_candidate: false,
                send_first_with_space_one_page: false,
                use_override_table: String::new(),
                use_encoding: String::new(),
            }
        } else if lower.contains("cj") && lower.ends_with("cin") {
            Self {
                compose_while_typing: false,
                clear_reading_on_error: true,
                should_commit_at_max_radical_length: false,
                use_dynamic_frequency: false,
                match_one_char: Some('?'),
                match_zero_or_more_char: Some('*'),
                max_radical_length: 5,
                use_space_as_first_candidate: false,
                send_first_with_space_one_page: true,
                use_override_table: String::new(),
                use_encoding: String::new(),
            }
        } else if lower.contains("simplex") && lower.ends_with("cin") {
            Self {
                compose_while_typing: false,
                clear_reading_on_error: true,
                should_commit_at_max_radical_length: true,
                use_dynamic_frequency: false,
                match_one_char: None,
                match_zero_or_more_char: None,
                max_radical_length: 2,
                use_space_as_first_candidate: false,
                send_first_with_space_one_page: false,
                use_override_table: String::new(),
                use_encoding: String::new(),
            }
        } else {
            // Custom Generic .cin tables (HK.cin, etc.): live auto-compose + dynamic usage-frequency by default.
            Self {
                compose_while_typing: true,
                clear_reading_on_error: false,
                should_commit_at_max_radical_length: false,
                use_dynamic_frequency: true,
                match_one_char: Some('?'),
                match_zero_or_more_char: Some('*'),
                max_radical_length: 20,
                use_space_as_first_candidate: false,
                send_first_with_space_one_page: false,
                use_override_table: String::new(),
                use_encoding: String::new(),
            }
        }
    }
}

pub struct EngineRuntime {
    data_dir: PathBuf,
    user_dir: PathBuf,
    startup_locale: String,
    locale: String,
    lexicon: Arc<LexiconStore>,
    loader_plist: PlistFile,
    module_plists: BTreeMap<String, PlistFile>,
    user_cins: BTreeMap<String, Arc<CinTable>>,
    user_cin_stamps: BTreeMap<PathBuf, (u64, u64)>,
    user_cache: UserLearningCache,
    appearance: AppearanceSettings,
    symbol_categories: Mutex<Option<Vec<SymbolCategory>>>,
    user_canned_stamp: Option<(u64, u64)>,
    user_canned_txt_stamp: Option<(u64, u64)>,
    last_reload_check_tick: u64,
    last_tracked_module_id: String,
}

impl EngineRuntime {
    pub fn initialize(
        data_dir: PathBuf,
        user_dir: PathBuf,
        locale: String,
    ) -> Result<Self, String> {
        let _ = fs::create_dir_all(&user_dir);
        let _ = fs::create_dir_all(user_dir.join("DataTables").join("Generic"));
        let _ = fs::create_dir_all(user_dir.join("OVIMMandarinPackage"));

        let db_dir = data_dir.join("Databases");
        let klm_path = db_dir.join("KeyKeyLexicon.klm");
        let sqlite_path = db_dir.join("KeyKey.db");

        let lexicon = if klm_path.is_file() {
            match LexiconStore::open_mmap_shared(&klm_path) {
                Ok(store) => store,
                Err(klm_err) => {
                    if sqlite_path.is_file() {
                        Arc::new(LexiconStore::load_from_sqlite_readonly(&sqlite_path).map_err(|db_err| {
                            format!("KLM open failed ({klm_err}) and KeyKey.db fallback failed ({db_err})")
                        })?)
                    } else {
                        return Err(format!("KeyKeyLexicon.klm failed ({klm_err}) and KeyKey.db missing"));
                    }
                }
            }
        } else if sqlite_path.is_file() {
            Arc::new(LexiconStore::load_from_sqlite_readonly(&sqlite_path)?)
        } else {
            return Err(format!(
                "Neither KeyKeyLexicon.klm nor KeyKey.db found in {}",
                db_dir.display()
            ));
        };

        let loader_plist_path = user_dir.join(format!("{LOADER_IDENTIFIER}.plist"));
        let mut loader_plist = PlistFile::open_or_new(loader_plist_path, true);
        if loader_plist
            .root()
            .get_str("PrimaryInputMethod")
            .unwrap_or("")
            .is_empty()
        {
            loader_plist
                .root_mut()
                .set_string("PrimaryInputMethod", DEFAULT_PRIMARY_INPUT_METHOD);
            let _ = loader_plist.write();
        }

        let user_phrase_db = user_dir
            .join("OVIMMandarinPackage")
            .join("SmartMandarinUserData.db");
        let user_cache = user_db::load_user_cache(&user_phrase_db, 200).unwrap_or_default();

        let user_canned_stamp = win_ffi::file_write_stamp(&user_dir.join("UserCannedMessages.plist"));
        let user_canned_txt_stamp =
            win_ffi::file_write_stamp(&user_dir.join("UserCannedMessages.txt"));

        let mut rt = Self {
            data_dir,
            user_dir,
            startup_locale: locale.clone(),
            locale,
            lexicon,
            loader_plist,
            module_plists: BTreeMap::new(),
            user_cins: BTreeMap::new(),
            user_cin_stamps: BTreeMap::new(),
            user_cache,
            appearance: AppearanceSettings::default(),
            symbol_categories: Mutex::new(None),
            user_canned_stamp,
            user_canned_txt_stamp,
            last_reload_check_tick: 0,
            last_tracked_module_id: String::new(),
        };

        let _ = rt.scan_user_cins(true);
        rt.reconcile_primary_input_method();
        rt.refresh_appearance_settings();
        rt.last_tracked_module_id = rt.primary_input_method();
        let active_im = rt.last_tracked_module_id.clone();
        rt.ensure_module_plist_loaded(&active_im);
        Ok(rt)
    }

    pub fn data_dir(&self) -> &Path {
        &self.data_dir
    }

    pub fn user_dir(&self) -> &Path {
        &self.user_dir
    }

    pub fn user_phrase_db_path(&self) -> PathBuf {
        self.user_dir
            .join("OVIMMandarinPackage")
            .join("SmartMandarinUserData.db")
    }

    pub fn locale(&self) -> &str {
        &self.locale
    }

    pub fn database_version(&self) -> &str {
        self.lexicon.version()
    }

    pub fn is_mmap_active(&self) -> bool {
        self.lexicon.is_mmap_active()
    }

    pub fn unigram_count(&self) -> usize {
        self.lexicon.unigram_count()
    }

    pub fn bigram_count(&self) -> usize {
        self.lexicon.bigram_count()
    }

    pub fn appearance_settings(&self) -> &AppearanceSettings {
        &self.appearance
    }

    pub fn symbol_categories(&self) -> Vec<SymbolCategory> {
        let mut guard = self
            .symbol_categories
            .lock()
            .unwrap_or_else(|e| e.into_inner());
        if let Some(ref cats) = *guard {
            return cats.clone();
        }
        let built = self.build_symbol_categories();
        *guard = Some(built.clone());
        built
    }

    pub fn primary_input_method(&self) -> String {
        let p = self
            .loader_plist
            .root()
            .get_str("PrimaryInputMethod")
            .unwrap_or("");
        if p.is_empty() {
            DEFAULT_PRIMARY_INPUT_METHOD.to_string()
        } else {
            p.to_string()
        }
    }

    pub fn available_input_methods(&self) -> Vec<InputMethodInfo> {
        let suppressed: HashSet<String> = self
            .loader_plist
            .root()
            .get_string_array("ModulesSuppressedFromUI")
            .into_iter()
            .collect();

        let mut list = Vec::new();
        let loc = self.locale.as_str();
        let push_im = |list: &mut Vec<InputMethodInfo>, id: &str, name: String| {
            let is_sup = suppressed.contains(id)
                || (id == "TraditionalMandarin" && suppressed.contains("TraditionalMandarins"));
            list.push(InputMethodInfo {
                identifier: id.to_string(),
                localized_name: name,
                suppressed: is_sup,
            });
        };

        let ui_loc = UiLocale::from_tag(loc);
        let canto_name = ui_loc
            .pick("智慧粵語", "智慧粤语", "Smart Cantonese")
            .to_string();
        push_im(&mut list, "SmartCantonese", canto_name);

        if let Some(rhk_name) = self.cin_localized_name_without_decode("Generic-Relaxhk-cin", loc) {
            push_im(&mut list, "Generic-Relaxhk-cin", rhk_name);
        }

        if let Some(q5_name) = self.cin_localized_name_without_decode("Generic-simplex5-hk-cin", loc) {
            push_im(&mut list, "Generic-simplex5-hk-cin", q5_name);
        }

        if let Some(cj5_name) = self.cin_localized_name_without_decode("Generic-cj5-hk-cin", loc) {
            push_im(&mut list, "Generic-cj5-hk-cin", cj5_name);
        }

        if let Some(sx_name) = self.cin_localized_name_without_decode("Generic-simplex-cin", loc) {
            push_im(&mut list, "Generic-simplex-cin", sx_name);
        }

        if let Some(cj_name) = self.cin_localized_name_without_decode("Generic-cj-cin", loc) {
            push_im(&mut list, "Generic-cj-cin", cj_name);
        }

        if let Some(st5_name) = self.cin_localized_name_without_decode("Generic-stroke5-cin", loc) {
            push_im(&mut list, "Generic-stroke5-cin", st5_name);
        }

        let smart_name = ui_loc
            .pick("好打注音", "好打注音", "Smart Phonetic")
            .to_string();
        push_im(&mut list, "SmartMandarin", smart_name);

        let trad_name = ui_loc
            .pick("傳統注音", "传统注音", "Traditional Phonetic")
            .to_string();
        push_im(&mut list, "TraditionalMandarin", trad_name);

        for (id, tbl) in &self.user_cins {
            if !list.iter().any(|x| x.identifier == *id) {
                push_im(&mut list, id, tbl.localized_name(loc));
            }
        }

        list
    }

    pub fn primary_input_method_localized_name(&self) -> String {
        let primary = self.primary_input_method();
        for im in self.available_input_methods() {
            if im.identifier == primary {
                return im.localized_name;
            }
        }
        primary
    }

    pub fn set_primary_input_method(&mut self, identifier: &str) -> bool {
        if identifier.is_empty() {
            return false;
        }
        let all = self.available_input_methods();
        let canonical = all
            .iter()
            .find(|im| im.identifier == identifier)
            .or_else(|| {
                all.iter()
                    .find(|im| im.identifier.eq_ignore_ascii_case(identifier))
            })
            .map(|im| im.identifier.clone());
        let Some(canonical_id) = canonical else {
            return false;
        };
        let prev = self.primary_input_method();
        self.loader_plist
            .root_mut()
            .set_string("PrimaryInputMethod", &canonical_id);
        if !self.loader_plist.write() {
            self.loader_plist
                .root_mut()
                .set_string("PrimaryInputMethod", prev);
            return false;
        }
        self.ensure_module_plist_loaded(&canonical_id);
        self.last_tracked_module_id = canonical_id;
        true
    }

    pub fn cycle_next_input_method(&mut self) -> String {
        let all = self.available_input_methods();
        let mut enabled: Vec<String> = all
            .iter()
            .filter(|im| !im.suppressed)
            .map(|im| im.identifier.clone())
            .collect();
        if enabled.is_empty() {
            enabled = all.into_iter().map(|im| im.identifier).collect();
        }
        if enabled.is_empty() {
            return String::new();
        }
        let current = self.primary_input_method();
        let next_idx = enabled
            .iter()
            .position(|id| id == &current)
            .map(|i| (i + 1) % enabled.len())
            .unwrap_or(0);
        let next = enabled[next_idx].clone();
        let _ = self.set_primary_input_method(&next);
        next
    }

    pub fn is_simplified_chinese_enabled(&self) -> bool {
        self.loader_plist
            .root()
            .get_string_array("ActivatedOutputFilters")
            .iter()
            .any(|x| x == SIMPLIFIED_FILTER_ID)
    }

    pub fn set_simplified_chinese_enabled(&mut self, enabled: bool) -> bool {
        let mut filters = self
            .loader_plist
            .root()
            .get_string_array("ActivatedOutputFilters");
        let currently = filters.iter().any(|x| x == SIMPLIFIED_FILTER_ID);
        if currently != enabled {
            if enabled {
                filters.push(SIMPLIFIED_FILTER_ID.to_string());
            } else {
                filters.retain(|x| x != SIMPLIFIED_FILTER_ID);
            }
            self.loader_plist
                .root_mut()
                .set_string_array("ActivatedOutputFilters", filters);
            let _ = self.loader_plist.write();
        }
        self.is_simplified_chinese_enabled()
    }

    pub fn toggle_simplified_chinese(&mut self) -> bool {
        let next = !self.is_simplified_chinese_enabled();
        self.set_simplified_chinese_enabled(next)
    }

    pub fn active_reverse_lookup(&self) -> String {
        for af in self
            .loader_plist
            .root()
            .get_string_array("ActivatedAroundFilters")
        {
            if af.starts_with("ReverseLookup-") {
                return af;
            }
        }
        String::new()
    }

    pub fn set_reverse_lookup(&mut self, identifier: &str) -> bool {
        let mut filters = self
            .loader_plist
            .root()
            .get_string_array("ActivatedAroundFilters");
        filters.retain(|x| !x.starts_with("ReverseLookup-"));
        if !identifier.is_empty() {
            filters.push(identifier.to_string());
        }
        self.loader_plist
            .root_mut()
            .set_string_array("ActivatedAroundFilters", filters);
        if !self.loader_plist.write() {
            return false;
        }
        self.active_reverse_lookup() == identifier
    }

    pub fn is_around_filter_activated(&self, filter_id: &str) -> bool {
        self.loader_plist
            .root()
            .get_string_array("ActivatedAroundFilters")
            .iter()
            .any(|x| x == filter_id)
    }

    pub fn convert_output_filters(&self, input: &str) -> String {
        if input.is_empty() || !self.is_simplified_chinese_enabled() {
            return input.to_string();
        }
        self.lexicon.convert_tc2sc(input)
    }

    pub fn check_and_reload_config_if_needed(&mut self, force: bool, signaled: bool) -> bool {
        self.check_and_reload_config_impl(force, signaled, force || signaled)
    }

    pub fn check_and_reload_config_stamps_now(&mut self, signaled: bool) -> bool {
        self.check_and_reload_config_impl(false, signaled, true)
    }

    fn check_and_reload_config_impl(
        &mut self,
        force: bool,
        signaled: bool,
        ignore_throttle: bool,
    ) -> bool {
        let now = win_ffi::tick_count_ms();
        if !ignore_throttle
            && self.last_reload_check_tick != 0
            && now.saturating_sub(self.last_reload_check_tick) < CONFIG_POLL_INTERVAL_MS
        {
            return false;
        }
        self.last_reload_check_tick = now;

        let cins_changed = self.scan_user_cins(false);
        let loader_changed = self.loader_plist.reload_if_changed(force || signaled);
        if self
            .loader_plist
            .root()
            .get_str("PrimaryInputMethod")
            .unwrap_or("")
            .is_empty()
        {
            self.loader_plist
                .root_mut()
                .set_string("PrimaryInputMethod", DEFAULT_PRIMARY_INPUT_METHOD);
        }
        let reconciled = self.reconcile_primary_input_method();

        let active_im = self.primary_input_method();
        self.ensure_module_plist_loaded(&active_im);
        let active_switched = active_im != self.last_tracked_module_id;
        let mut module_changed = false;
        for (mod_id, mp) in self.module_plists.iter_mut() {
            let force_this = force || signaled || (active_switched && mod_id == &active_im);
            if mp.reload_if_changed(force_this) {
                module_changed = true;
            }
        }
        self.last_tracked_module_id = active_im;

        let user_canned_path = self.user_dir.join("UserCannedMessages.plist");
        let cur_canned_stamp = win_ffi::file_write_stamp(&user_canned_path);
        let user_canned_txt_path = self.user_dir.join("UserCannedMessages.txt");
        let cur_canned_txt_stamp = win_ffi::file_write_stamp(&user_canned_txt_path);
        let canned_changed = cur_canned_stamp != self.user_canned_stamp
            || cur_canned_txt_stamp != self.user_canned_txt_stamp;

        let prev_locale = self.locale.clone();
        let appearance_updated = loader_changed
            || module_changed
            || cins_changed
            || reconciled
            || canned_changed
            || force
            || signaled;
        if appearance_updated {
            self.refresh_appearance_settings();
        }
        if canned_changed || force || signaled || self.locale != prev_locale {
            self.user_canned_stamp = cur_canned_stamp;
            self.user_canned_txt_stamp = cur_canned_txt_stamp;
            *self
                .symbol_categories
                .lock()
                .unwrap_or_else(|e| e.into_inner()) = None;
        }

        // Cross-process DEF-002 epoch sync for SmartMandarinUserData.db (phrases, bigrams, generic MRU order)
        let db_path = self.user_phrase_db_path();
        user_db::check_and_reload_user_cache_if_stale(&db_path, &mut self.user_cache);
        appearance_updated
    }

    fn reconcile_primary_input_method(&mut self) -> bool {
        let all = self.available_input_methods();
        if all.is_empty() {
            return false;
        }
        let current = self.primary_input_method();
        if all
            .iter()
            .any(|im| im.identifier == current && !im.suppressed)
        {
            return false;
        }
        let replacement = all
            .iter()
            .find(|im| !im.suppressed)
            .or_else(|| all.first())
            .map(|im| im.identifier.clone());
        let Some(next_id) = replacement else {
            return false;
        };
        if next_id == current {
            return false;
        }
        self.loader_plist
            .root_mut()
            .set_string("PrimaryInputMethod", &next_id);
        let _ = self.loader_plist.write();
        self.ensure_module_plist_loaded(&next_id);
        self.last_tracked_module_id = next_id;
        true
    }

    pub fn flush_user_cache(&mut self) {
        let db_path = self.user_phrase_db_path();
        let _ = user_db::flush_or_reload_user_cache(&db_path, &mut self.user_cache);
    }

    fn ensure_module_plist_loaded(&mut self, module_id: &str) {
        if module_id.is_empty() || self.module_plists.contains_key(module_id) {
            return;
        }
        let path = self
            .user_dir
            .join(format!("{LOADER_IDENTIFIER}.{module_id}.plist"));
        let pf = PlistFile::open_or_new(path, true);
        self.module_plists.insert(module_id.to_string(), pf);
    }

    fn module_plist_root(&self, module_id: &str) -> Option<&PlistValue> {
        self.module_plists.get(module_id).map(|p| p.root())
    }

    fn smart_cantonese_config(&self) -> SmartCantoneseConfig {
        let mut cfg = SmartCantoneseConfig::default();
        if let Some(root) = self.module_plist_root("SmartCantonese") {
            if let Some(sc) = root.get_str("RomanizationScheme") {
                cfg.scheme = CantoneseScheme::from_name(sc);
            }
            cfg.fuzzy_lazy_sounds = root.get_bool("FuzzyLazySounds", false);
            cfg.enable_initial_abbreviations =
                root.get_bool("EnableInitialAbbreviations", false);
            if let Some(sk) = root.get_str("CandidateSelectionKeys") {
                let chars: Vec<char> = sk.chars().collect();
                if chars.len() >= 4 {
                    cfg.selection_keys = chars;
                }
            }
            let bs = root.get_i32("ComposingTextBufferSize", 15);
            cfg.buffer_size = bs.clamp(4, 40) as usize;
            cfg.show_candidate_list_with_space =
                root.get_bool("ShowCandidateListWithSpace", false);
            cfg.clear_composing_text_with_esc =
                root.get_bool("ClearComposingTextWithEsc", true);
            cfg.move_cursor_after_selection =
                root.get_bool("MoveCursorAfterSelection", false);
            cfg.cursor_at_end_of_target_block =
                root.get_bool("CandidateCursorAtEndOfTargetBlock", false);
            cfg.use_space_as_first_candidate =
                root.get_bool("UseSpaceAsFirstCandidateSelectionKey", false);
            cfg.shift_key_always_commit_uppercase =
                root.get_bool("ShiftKeyAlwaysCommitUppercaseCharacters", true);
            cfg.use_dynamic_frequency = root.get_bool("UseDynamicFrequency", true);
            cfg.allow_numeric_tone_input = root.get_bool("AllowNumericToneInput", false);
        }
        cfg
    }

    fn smart_mandarin_config(&self) -> SmartMandarinConfig {
        let mut cfg = SmartMandarinConfig::default();
        if let Some(root) = self.module_plist_root("SmartMandarin") {
            if let Some(ln) = root.get_str("KeyboardLayout") {
                cfg.layout = KeyboardLayout::from_name(ln);
                cfg.selection_keys = cfg.layout.default_selection_keys().chars().collect();
            }
            if let Some(sk) = root.get_str("CandidateSelectionKeys") {
                let chars: Vec<char> = sk.chars().collect();
                if chars.len() >= 4 {
                    cfg.selection_keys = chars;
                }
            }
            let bs = root.get_i32("ComposingTextBufferSize", 15);
            cfg.buffer_size = bs.clamp(4, 40) as usize;
            cfg.show_candidate_list_with_space =
                root.get_bool("ShowCandidateListWithSpace", false);
            cfg.clear_composing_text_with_esc =
                root.get_bool("ClearComposingTextWithEsc", true);
            cfg.move_cursor_after_selection =
                root.get_bool("MoveCursorAfterSelection", false);
            cfg.cursor_at_end_of_target_block =
                root.get_bool("CandidateCursorAtEndOfTargetBlock", false);
            cfg.use_space_as_first_candidate =
                root.get_bool("UseSpaceAsFirstCandidateSelectionKey", false);
            cfg.shift_key_always_commit_uppercase =
                root.get_bool("ShiftKeyAlwaysCommitUppercaseCharacters", false);
        }
        cfg
    }

    fn traditional_mandarin_config(&self) -> TraditionalMandarinConfig {
        let mut cfg = TraditionalMandarinConfig::default();
        if let Some(root) = self.module_plist_root("TraditionalMandarin") {
            if let Some(ln) = root.get_str("KeyboardLayout") {
                cfg.layout = KeyboardLayout::from_name(ln);
                cfg.selection_keys = cfg.layout.default_selection_keys().chars().collect();
            }
            if let Some(sk) = root.get_str("CandidateSelectionKeys") {
                let chars: Vec<char> = sk.chars().collect();
                if chars.len() >= 4 {
                    cfg.selection_keys = chars;
                }
            }
            if let Some(enc) = root.get_str("UseCharactersSupportedByEncoding") {
                cfg.use_encoding = enc.trim().to_string();
            }
        }
        cfg
    }

    fn generic_im_config(&self, module_id: &str) -> GenericImConfig {
        let mut cfg = GenericImConfig::defaults_for(module_id);
        // Honor `%max_keystroke` and `%auto_compose` directives declared inside custom `.cin` headers
        // as defaults before per-module user plist overrides.
        if let Some(cin) = self.lookup_cin_table(module_id) {
            if let Some(mk) = cin.max_keystroke {
                cfg.max_radical_length = mk.clamp(1, 128);
            }
            if let Some(ac) = cin.auto_compose {
                cfg.compose_while_typing = ac;
            }
        }
        if let Some(root) = self.module_plist_root(module_id) {
            cfg.compose_while_typing = root.get_bool("ComposeWhileTyping", cfg.compose_while_typing);
            cfg.clear_reading_on_error = root.get_bool(
                "ClearReadingBufferAtCompositionError",
                cfg.clear_reading_on_error,
            );
            cfg.should_commit_at_max_radical_length = root.get_bool(
                "ShouldCommitAtMaximumRadicalLength",
                cfg.should_commit_at_max_radical_length,
            );
            cfg.use_dynamic_frequency =
                root.get_bool("UseDynamicFrequency", cfg.use_dynamic_frequency);
            if let Some(s) = root.get_str("MatchOneChar") {
                cfg.match_one_char = s.chars().next();
            }
            if let Some(s) = root.get_str("MatchZeroOrMoreChar") {
                cfg.match_zero_or_more_char = s.chars().next();
            }
            let ml = root.get_i32("MaximumRadicalLength", cfg.max_radical_length as i32);
            if ml >= 1 {
                cfg.max_radical_length = ml.min(128) as usize;
            }
            cfg.use_space_as_first_candidate = root.get_bool(
                "UseSpaceAsFirstCandidateSelectionKey",
                cfg.use_space_as_first_candidate,
            );
            cfg.send_first_with_space_one_page = root.get_bool(
                "SendFirstCandidateWithSpaceWithOnePageList",
                cfg.send_first_with_space_one_page,
            );
            if let Some(ov) = root.get_str("UseOverrideTable") {
                cfg.use_override_table = ov.trim().to_string();
            }
            if let Some(enc) = root.get_str("UseCharactersSupportedByEncoding") {
                cfg.use_encoding = enc.trim().to_string();
            }
        }
        cfg
    }

    fn normalize_generic_query_key(module_id: &str, cin: &CinTable, pat: &str) -> String {
        if module_id.eq_ignore_ascii_case("Generic-stroke5-cin") {
            return pat
                .chars()
                .map(|c| match c.to_ascii_lowercase() {
                    'w' => 'h',
                    'a' => 'p',
                    'd' => 'n',
                    other => other,
                })
                .collect();
        }
        if cin.case_sensitive {
            pat.to_string()
        } else {
            pat.to_ascii_lowercase()
        }
    }

    fn lookup_generic_candidates(
        &self,
        module_id: &str,
        cin: &CinTable,
        cfg: &GenericImConfig,
        pat: &str,
        limit: usize,
    ) -> (Vec<String>, bool) {
        let eff_pat = Self::normalize_generic_query_key(module_id, cin, pat);
        let all_wc = !eff_pat.is_empty()
            && eff_pat
                .chars()
                .all(|c| Some(c) == cfg.match_one_char || Some(c) == cfg.match_zero_or_more_char);
        // If a lone wildcard character (such as `?` -> `？` or `*` -> `＊, †, ‡, §` in Cangjie 3)
        // is defined as an exact key in the `.cin` table, serve its exact punctuation entries
        // instead of expanding it as a wildcard.
        let exact_wc_punct = if all_wc && eff_pat.chars().count() == 1 {
            let exact = cin.lookup_exact(&eff_pat);
            if !exact.is_empty() {
                Some(exact)
            } else {
                None
            }
        } else {
            None
        };
        let has_wc = exact_wc_punct.is_none()
            && eff_pat
                .chars()
                .any(|c| Some(c) == cfg.match_one_char || Some(c) == cfg.match_zero_or_more_char);
        let is_cangjie = module_id.eq_ignore_ascii_case("Generic-cj-cin")
            || module_id.eq_ignore_ascii_case("Generic-cj5-hk-cin");
        // Never allow an all-wildcard query (e.g., lone `*` in Cangjie 5) to trigger an unbounded
        // full-table scan + Win32 CP950 check on the UI thread.
        let wc_limit = if has_wc && is_cangjie && !all_wc {
            usize::MAX
        } else {
            limit
        };
        let mut cands = if let Some(exact) = exact_wc_punct {
            exact
        } else {
            cin.lookup_wildcard(
                &eff_pat,
                cfg.match_one_char,
                cfg.match_zero_or_more_char,
                wc_limit,
            )
        };
        if has_wc && is_cangjie && cands.len() > 1 {
            // 1. For `<head>*<tail>` (e.g. `o*f` 人*火 or `t*d` 廿*木), prioritize the paired Quick
            //    table's familiar order (filtered to characters that actually match this Cangjie
            //    generation's wildcard hits).
            let mut prioritized: Vec<String> = Vec::with_capacity(cands.len());
            let mut placed: HashSet<String> = HashSet::new();
            let pat_chars: Vec<char> = eff_pat.chars().collect();
            if pat_chars.len() == 3
                && Some(pat_chars[1]) == cfg.match_zero_or_more_char
                && pat_chars[0].is_ascii_alphabetic()
                && pat_chars[2].is_ascii_alphabetic()
            {
                let paired_quick_id = if module_id.eq_ignore_ascii_case("Generic-cj5-hk-cin") {
                    "Generic-simplex5-hk-cin"
                } else {
                    "Generic-simplex-cin"
                };
                if let Some(quick_tbl) = self.lookup_cin_table(paired_quick_id) {
                    let quick_key: String = [pat_chars[0], pat_chars[2]].iter().collect();
                    let wc_set: HashSet<&str> = cands.iter().map(|s| s.as_str()).collect();
                    for qv in quick_tbl.lookup_exact(&quick_key) {
                        if wc_set.contains(qv.as_str()) && placed.insert(qv.clone()) {
                            prioritized.push(qv);
                        }
                    }
                }
            }
            // 2. Rank remaining wildcard hits by commonness tier (daily Cantonese/Traditional
            //    lexicon -> Big5/CP950 -> rare CJK extensions) while preserving shortest-code
            //    order within each tier.
            let mut rest: Vec<(u8, String)> = Vec::new();
            for ch in cands.drain(..) {
                if !placed.insert(ch.clone()) {
                    continue;
                }
                let tier = if self.lexicon.has_unigrams(&format!("@CR:{ch}"))
                    || !self.lexicon.find_bpmf_keys_for_char(&ch).is_empty()
                {
                    0u8
                } else if win_ffi::is_cp950_encodable(&ch) {
                    1u8
                } else {
                    2u8
                };
                rest.push((tier, ch));
            }
            rest.sort_by_key(|(tier, _)| *tier);
            prioritized.extend(rest.into_iter().map(|(_, ch)| ch));
            cands = prioritized;
        }
        // For Hong Kong 5-Stroke (`Generic-stroke5-cin`), also append prefix-matching characters
        // (shortest stroke length first) so typing the first 3–6 strokes surfaces matching chars live.
        // Gather up to `limit.max(256)` when dynamic frequency is enabled so promoted prefix hits
        // beyond `limit` (e.g. punctuation auto-commit `limit = 4`) are still promoted before truncation.
        let stroke_gather_limit = if !has_wc && cfg.use_dynamic_frequency {
            limit.max(256)
        } else {
            limit
        };
        if !has_wc
            && module_id.eq_ignore_ascii_case("Generic-stroke5-cin")
            && cands.len() < stroke_gather_limit
            && !eff_pat.is_empty()
        {
            let mut seen: HashSet<String> = cands.iter().cloned().collect();
            let mut prefix_hits: Vec<(usize, String)> = Vec::new();
            for (k, vals) in cin.entries.range(eff_pat.clone()..) {
                if !k.starts_with(&eff_pat) {
                    break;
                }
                if k == &eff_pat {
                    continue;
                }
                for v in vals {
                    if seen.insert(v.clone()) {
                        prefix_hits.push((k.len(), v.clone()));
                        if prefix_hits.len() >= stroke_gather_limit * 2 {
                            break;
                        }
                    }
                }
                if prefix_hits.len() >= stroke_gather_limit * 2 {
                    break;
                }
            }
            prefix_hits.sort_by_key(|(len, _)| *len);
            for (_, v) in prefix_hits {
                cands.push(v);
                if cands.len() >= stroke_gather_limit {
                    break;
                }
            }
        }
        if cfg.use_encoding.eq_ignore_ascii_case("BIG-5")
            && !module_id.to_ascii_lowercase().contains("ehq")
        {
            cands.retain(|c| win_ffi::is_cp950_encodable(c));
        }
        // Promote MRU / dynamic-frequency candidates BEFORE truncating to `limit` so auto-commit
        // queries with small limits (e.g. punctuation auto-commit `limit = 4`) honor promoted #1
        // choices even when their static table index was `>= 4`.
        if !has_wc && cfg.use_dynamic_frequency && cands.len() > 1 {
            if let Some(ordered) = self
                .user_cache
                .generic_orders
                .get(&(module_id.to_string(), eff_pat))
            {
                let mut reordered = Vec::with_capacity(cands.len());
                let mut seen: HashSet<&str> = HashSet::new();
                for entry in ordered {
                    let preferred = entry.candidate.as_str();
                    if cands.iter().any(|c| c == preferred) && seen.insert(preferred) {
                        reordered.push(entry.candidate.clone());
                    }
                }
                for orig in &cands {
                    if seen.insert(orig.as_str()) {
                        reordered.push(orig.clone());
                    }
                }
                cands = reordered;
            }
        }
        if cands.len() > limit {
            cands.truncate(limit);
        }
        (cands, has_wc)
    }

    fn cin_localized_name_without_decode(&self, module_id: &str, locale: &str) -> Option<String> {
        if let Some(u) = self.user_cins.get(module_id).or_else(|| {
            self.user_cins
                .iter()
                .find(|(k, _)| k.eq_ignore_ascii_case(module_id))
                .map(|(_, v)| v)
        }) {
            return Some(u.localized_name(locale));
        }
        self.lexicon.system_cin_localized_name(module_id, locale)
    }

    fn lookup_cin_table(&self, module_id: &str) -> Option<Arc<CinTable>> {
        self.user_cins
            .get(module_id)
            .cloned()
            .or_else(|| {
                self.user_cins
                    .iter()
                    .find(|(k, _)| k.eq_ignore_ascii_case(module_id))
                    .map(|(_, v)| v.clone())
            })
            .or_else(|| self.lexicon.system_cin(module_id))
    }

    fn scan_user_cins(&mut self, force: bool) -> bool {
        let mut current_stamps: BTreeMap<PathBuf, (u64, u64)> = BTreeMap::new();
        let data_gen_dir = self.data_dir.join("DataTables").join("Generic");
        let user_gen_dir = self.user_dir.join("DataTables").join("Generic");
        let collect_dir = |dir: &Path, stamps: &mut BTreeMap<PathBuf, (u64, u64)>| -> Vec<PathBuf> {
            let mut files = Vec::new();
            if let Ok(entries) = fs::read_dir(dir) {
                for entry in entries.flatten() {
                    let path = entry.path();
                    if path
                        .extension()
                        .and_then(|e| e.to_str())
                        .map(|e| e.eq_ignore_ascii_case("cin"))
                        .unwrap_or(false)
                    {
                        let stamp = win_ffi::file_write_stamp(&path).unwrap_or((1, 0));
                        stamps.insert(path.clone(), stamp);
                        files.push(path);
                    }
                }
            }
            files.sort();
            files
        };
        let data_files = collect_dir(&data_gen_dir, &mut current_stamps);
        let user_files = if user_gen_dir == data_gen_dir {
            Vec::new()
        } else {
            collect_dir(&user_gen_dir, &mut current_stamps)
        };
        if !force && current_stamps == self.user_cin_stamps {
            return false;
        }
        self.user_cins.clear();
        // Load `data_dir` tables FIRST and `user_dir` tables SECOND so user `.cin` tables ALWAYS
        // override same-named system/shared `data_dir` tables regardless of drive letters or casing.
        for (is_user_tier, files) in [(false, data_files), (true, user_files)] {
            for path in files {
                // Match PreferencesForm.cs / CinHelper.cs (`"Generic-" + fileName.Replace('.', '-')`)
                // preserving case and replacing all dots (e.g. `Boshiamy.v2.cin` -> `Generic-Boshiamy-v2-cin`).
                if let Some(file_name) = path.file_name().and_then(|s| s.to_str()) {
                    let id = format!("Generic-{}", file_name.replace('.', "-"));
                    if let Ok(tbl) = CinTable::parse_file(&id, &path) {
                        if !tbl.entries.is_empty() {
                            if is_user_tier {
                                self.user_cins.retain(|k, _| !k.eq_ignore_ascii_case(&id));
                            }
                            self.user_cins.insert(id, Arc::new(tbl));
                        }
                    }
                }
            }
        }
        self.user_cin_stamps = current_stamps;
        true
    }

    fn refresh_appearance_settings(&mut self) {
        let root = self.loader_plist.root();
        let mut app = AppearanceSettings::default();
        if let Some(style) = root.get_str("OneDimensionalCandidatePanelStyle") {
            app.horizontal_candidate_panel = style == "horizontal";
        }
        if let Some(tm) = root.get_str("Win11ThemeMode") {
            if matches!(tm, "Auto" | "Dark" | "Light" | "Classic") {
                app.theme_mode = tm.to_string();
            }
        }
        let sz = root.get_i32("CandidateListFontSize", 14);
        if (11..=28).contains(&sz) {
            app.candidate_font_size = sz;
        }
        app.show_notify_window = root.get_bool("ShouldUseNotifyWindow", false);
        app.play_sound_on_typing_error = root.get_bool("ShouldPlaySoundOnTypingError", true);
        app.ignore_shift_toggle = root.get_bool("IgnoreShiftAsAlphanumericModeToggleKey", false);
        app.caps_lock_alphanumeric =
            root.get_bool("EnablesCapsLockAsAlphanumericModeToggle", false);
        if let Some(mode) = root.get_str("InitialInputMode") {
            if matches!(mode, "Chinese" | "English") {
                app.initial_input_mode = mode.to_string();
            }
        }
        app.chinese_converter_toggle_key = match root.get_str("ChineseConverterToggleKey") {
            Some(s) => {
                if s.eq_ignore_ascii_case("none") || s.is_empty() {
                    String::new()
                } else {
                    s.chars()
                        .next()
                        .filter(|c| c.is_ascii_alphanumeric())
                        .map(|c| c.to_ascii_lowercase().to_string())
                        .unwrap_or_default()
                }
            }
            None => "s".to_string(),
        };
        let eff_locale = root
            .get_str("UiLanguage")
            .filter(|s| !s.trim().is_empty())
            .map(|s| s.trim().to_string())
            .unwrap_or_else(|| self.startup_locale.clone());
        app.ui_language = eff_locale.clone();
        self.locale = eff_locale;
        app.toggle_im_with_ctrl_backslash =
            root.get_bool("ToggleInputMethodWithControlBackslash", true);
        app.repeat_last_commit_text_key = match root.get_str("RepeatLastCommitTextKey") {
            Some(s) => {
                if s.eq_ignore_ascii_case("none") || s.is_empty() {
                    String::new()
                } else {
                    s.chars()
                        .next()
                        .filter(|c| c.is_ascii_alphanumeric())
                        .map(|c| c.to_ascii_lowercase().to_string())
                        .unwrap_or_default()
                }
            }
            None => "g".to_string(),
        };
        app.one_key_trigger = match root.get_str("OneKeyTriggerKey") {
            Some("ms") => "ms".into(),
            Some("msctrl") => "msctrl".into(),
            Some(s) => {
                if s.eq_ignore_ascii_case("none") || s.is_empty() {
                    String::new()
                } else {
                    s.chars()
                        .next()
                        .filter(|&c| c == '`' || c == '~')
                        .map(|c| c.to_string())
                        .unwrap_or_default()
                }
            }
            None => String::new(),
        };
        app.show_floating_bar = if root.get_str("ShouldShowFloatingBar").is_some() {
            root.get_bool("ShouldShowFloatingBar", true)
        } else if root.get_str("ShouldUseSystemTray").is_some() {
            !root.get_bool("ShouldUseSystemTray", false)
        } else {
            true
        };
        app.floating_bar_mini_mode = if root.get_str("FloatingBarMiniMode").is_some() {
            root.get_bool("FloatingBarMiniMode", false)
        } else {
            root.get_bool("ShouldUseMiniMode", false)
        };
        app.floating_bar_pos_x = root.get_i32("FloatingBarPosX", -1);
        app.floating_bar_pos_y = root.get_i32("FloatingBarPosY", -1);
        app.transparent_status_bar = root.get_bool("ShouldUseTransparentStatusBar", false);
        app.use_floating_input_buffer = root.get_bool("ShouldUseFloatingInputBuffer", false);
        app.keyboard_follow_cursor = root.get_bool("KeyboardFormShouldFollowCursor", true);
        app.highlight_color = root
            .get_str("HighlightColor")
            .unwrap_or("")
            .trim()
            .to_string();
        app.background_color = root
            .get_str("CandidateWindowBackgroundColor")
            .unwrap_or("")
            .trim()
            .to_string();
        app.text_color = root
            .get_str("CandidateWindowTextColor")
            .unwrap_or("")
            .trim()
            .to_string();
        app.last_symbol_table_page = root.get_i32("LastSymbolTablePage", 0).max(0);
        self.appearance = app;
    }

    fn build_symbol_categories(&self) -> Vec<SymbolCategory> {
        let mut categories = Vec::new();

        let canned_xml = user_db::fetch_or_seed_user_persistence(
            &self.user_dir,
            "canned_messages",
            &self.lexicon.canned_messages_xml,
        );
        let sys_cats = parse_canned_categories_from_xml_for_locale(&canned_xml, &self.locale);
        let has_sys_common = sys_cats.iter().any(|c| {
            c.name == "常用符號"
                || c.name == "常用符号"
                || c.name.eq_ignore_ascii_case("Common")
        });
        let has_sys_cats = !sys_cats.is_empty();
        if !has_sys_common {
            // Offline / synthetic fallback when CannedMessages.plist has no Common category.
            categories.push(builtin_common_punctuation_category(&self.locale));
        }
        categories.extend(sys_cats);

        // Merge user-editable custom categories/snippets from %APPDATA%\KeyKey\UserCannedMessages.plist
        let user_canned_path = self.user_dir.join("UserCannedMessages.plist");
        let mut user_plist_cats = Vec::new();
        if let Ok(user_xml) = fs::read_to_string(&user_canned_path) {
            user_plist_cats = parse_canned_categories_from_xml_for_locale(&user_xml, &self.locale);
        }

        // Also support classic %APPDATA%\KeyKey\UserCannedMessages.txt (one message or Label\tValue per line)
        let user_txt_path = self.user_dir.join("UserCannedMessages.txt");
        let mut txt_items = Vec::new();
        let mut txt_labels = Vec::new();
        if let Ok(raw_bytes) = fs::read(&user_txt_path) {
            let txt_str = if raw_bytes.starts_with(&[0xEF, 0xBB, 0xBF]) {
                String::from_utf8_lossy(&raw_bytes[3..]).into_owned()
            } else if raw_bytes.starts_with(&[0xFF, 0xFE]) && raw_bytes.len() >= 2 {
                let u16s: Vec<u16> = raw_bytes[2..]
                    .chunks_exact(2)
                    .map(|c| u16::from_le_bytes([c[0], c[1]]))
                    .collect();
                String::from_utf16_lossy(&u16s)
            } else if raw_bytes.starts_with(&[0xFE, 0xFF]) && raw_bytes.len() >= 2 {
                let u16s: Vec<u16> = raw_bytes[2..]
                    .chunks_exact(2)
                    .map(|c| u16::from_be_bytes([c[0], c[1]]))
                    .collect();
                String::from_utf16_lossy(&u16s)
            } else {
                String::from_utf8_lossy(&raw_bytes).into_owned()
            };
            for raw_line in txt_str.lines() {
                let line = raw_line.trim();
                if line.is_empty() {
                    continue;
                }
                if let Some((lbl, val)) = line.split_once('\t') {
                    let lbl = lbl.trim();
                    let val = val.trim();
                    if !val.is_empty() {
                        txt_labels.push(if lbl.is_empty() { val.to_string() } else { lbl.to_string() });
                        txt_items.push(val.to_string());
                    }
                } else {
                    txt_labels.push(line.to_string());
                    txt_items.push(line.to_string());
                }
            }
        }

        let user_def_name = UiLocale::from_tag(&self.locale)
            .pick("用戶自訂", "用户自定义", "User Defined")
            .to_string();
        let mut has_user_defined = false;
        for mut cat in user_plist_cats {
            let is_ud = cat.name.eq_ignore_ascii_case("User Defined")
                || cat.name == "用戶自訂"
                || cat.name == "使用者自訂"
                || cat.name == "用户自定义";
            if is_ud {
                cat.items.extend(txt_items.drain(..));
                cat.labels.extend(txt_labels.drain(..));
                has_user_defined = true;
            }
            categories.push(cat);
        }
        if !has_user_defined && (has_sys_cats || !txt_items.is_empty()) {
            categories.push(SymbolCategory {
                name: user_def_name,
                items: txt_items,
                labels: txt_labels,
                is_button_list: false,
            });
        }
        categories
    }

    fn compute_reverse_lookup_tooltip(&self, committed: &str, active_im: &str) -> String {
        let rev_id = self.active_reverse_lookup();
        if rev_id.is_empty() || committed.is_empty() {
            return String::new();
        }
        let target = rev_id.strip_prefix("ReverseLookup-").unwrap_or("");
        if target == active_im
            || (active_im.contains("Mandarin") && target == "Mandarin-bpmf-cin")
        {
            return String::new();
        }
        // Select the trailing contiguous non-ASCII character run so characters separated by ASCII
        // (e.g. "香ABC港") are never joined into a phrase the user did not commit.
        let mut cjk_chars: Vec<String> = Vec::new();
        for c in committed.chars().rev() {
            if !c.is_ascii() {
                cjk_chars.push(c.to_string());
            } else if !cjk_chars.is_empty() {
                break;
            }
        }
        cjk_chars.reverse();
        if cjk_chars.is_empty() {
            return String::new();
        }
        // Support single characters AND 2..=4 character idioms/phrases cleanly.
        let targets: &[String] = if cjk_chars.len() <= 4 {
            &cjk_chars
        } else {
            &cjk_chars[cjk_chars.len() - 1..]
        };
        let label_target: String = targets.concat();
        let ui_loc = UiLocale::from_tag(&self.locale);
        let rev_word = ui_loc.pick("反查", "反查", " Lookup");

        let canto_scheme = match target {
            "Cantonese-Yale" => Some((CantoneseScheme::Yale, ui_loc.pick("耶魯", "耶鲁", "Yale"))),
            "Cantonese-Jyutping" => Some((CantoneseScheme::Jyutping, ui_loc.pick("粵拼", "粤拼", "Jyutping"))),
            "Cantonese-SidneyLau" => Some((CantoneseScheme::SidneyLau, ui_loc.pick("劉錫祥", "刘锡祥", "Sidney Lau"))),
            "Cantonese-EduHK" => Some((CantoneseScheme::EduHK, ui_loc.pick("教院", "教院", "EduHK"))),
            _ => None,
        };
        if let Some((scheme, label)) = canto_scheme {
            if active_im == "SmartCantonese" && self.smart_cantonese_config().scheme == scheme {
                return String::new();
            }
            if targets.len() == 1 {
                let readings = cantonese::lookup_cantonese_readings(&self.lexicon, &targets[0]);
                if readings.is_empty() {
                    return String::new();
                }
                return format!(
                    "{label}{rev_word} {}: {}",
                    targets[0],
                    cantonese::format_reverse_lookup_for_scheme(scheme, &readings)
                );
            }
            let mut per_char = Vec::new();
            for ch in targets {
                let readings = cantonese::lookup_cantonese_readings(&self.lexicon, ch);
                if let Some(&first) = readings.first() {
                    let formatted = if scheme == CantoneseScheme::Yale {
                        format!(
                            "{} ({})",
                            cantonese::jyutping_to_yale_diacritic(first),
                            cantonese::jyutping_to_yale_ascii(first)
                        )
                    } else {
                        cantonese::jyutping_toned_to_scheme(scheme, first, true)
                    };
                    per_char.push(formatted);
                } else {
                    per_char.push("?".to_string());
                }
            }
            if per_char.iter().all(|s| s == "?") {
                return String::new();
            }
            return format!("{label}{rev_word} {label_target}: {}", per_char.join(" · "));
        }
        if target == "Mandarin-bpmf-cin" {
            let label = ui_loc.pick("注音", "注音", "Bopomofo");
            if targets.len() == 1 {
                let keys = self.lexicon.find_bpmf_keys_for_char(&targets[0]);
                if keys.is_empty() {
                    return String::new();
                }
                let mut readings = Vec::new();
                for k in keys {
                    let composed = BopomofoSyllable::from_absolute_order_string(&k).composed_string();
                    if !composed.is_empty() && !readings.contains(&composed) {
                        readings.push(composed);
                    }
                }
                if readings.is_empty() {
                    return String::new();
                }
                return format!("{label}{rev_word} {}: {}", targets[0], readings.join(" / "));
            }
            let mut per_char = Vec::new();
            for ch in targets {
                let first = self
                    .lexicon
                    .find_bpmf_keys_for_char(ch)
                    .into_iter()
                    .map(|k| BopomofoSyllable::from_absolute_order_string(&k).composed_string())
                    .find(|s| !s.is_empty());
                per_char.push(first.unwrap_or_else(|| "?".to_string()));
            }
            if per_char.iter().all(|s| s == "?") {
                return String::new();
            }
            return format!("{label}{rev_word} {label_target}: {}", per_char.join(" · "));
        }
        if target == "Mandarin-bpmf-cin-HanyuPinyin" {
            let active_is_pinyin = (active_im == "SmartMandarin"
                && self.smart_mandarin_config().layout == KeyboardLayout::HanyuPinyin)
                || (active_im == "TraditionalMandarin"
                    && self.traditional_mandarin_config().layout == KeyboardLayout::HanyuPinyin);
            if active_is_pinyin {
                return String::new();
            }
            let label = ui_loc.pick("漢語拼音", "汉语拼音", "Pinyin");
            if targets.len() == 1 {
                let keys = self.lexicon.find_bpmf_keys_for_char(&targets[0]);
                if keys.is_empty() {
                    return String::new();
                }
                let mut pinyins = Vec::new();
                for k in keys {
                    let py = BopomofoSyllable::from_absolute_order_string(&k)
                        .hanyu_pinyin_string(true, false);
                    if !py.is_empty() && !pinyins.contains(&py) {
                        pinyins.push(py);
                    }
                }
                if pinyins.is_empty() {
                    return String::new();
                }
                return format!("{label}{rev_word} {}: {}", targets[0], pinyins.join(" / "));
            }
            let mut per_char = Vec::new();
            for ch in targets {
                let first = self
                    .lexicon
                    .find_bpmf_keys_for_char(ch)
                    .into_iter()
                    .map(|k| {
                        BopomofoSyllable::from_absolute_order_string(&k)
                            .hanyu_pinyin_string(true, false)
                    })
                    .find(|s| !s.is_empty());
                per_char.push(first.unwrap_or_else(|| "?".to_string()));
            }
            if per_char.iter().all(|s| s == "?") {
                return String::new();
            }
            return format!("{label}{rev_word} {label_target}: {}", per_char.join(" · "));
        }
        if let Some(cin) = self.lookup_cin_table(target) {
            let exact_rads = cin.reverse_lookup_radicals(committed);
            if !exact_rads.is_empty() {
                return format!(
                    "{}{rev_word} {committed}: {}",
                    cin.localized_name(&self.locale),
                    exact_rads.join(" / ")
                );
            }
            if targets.len() == 1 {
                let rads = cin.reverse_lookup_radicals(&targets[0]);
                if !rads.is_empty() {
                    return format!(
                        "{}{rev_word} {}: {}",
                        cin.localized_name(&self.locale),
                        targets[0],
                        rads.join(" / ")
                    );
                }
            } else {
                let mut per_char = Vec::new();
                for ch in targets {
                    let rads = cin.reverse_lookup_radicals(ch);
                    per_char.push(rads.into_iter().next().unwrap_or_else(|| "?".to_string()));
                }
                if !per_char.iter().all(|s| s == "?") {
                    return format!(
                        "{}{rev_word} {label_target}: {}",
                        cin.localized_name(&self.locale),
                        per_char.join(" · ")
                    );
                }
            }
        }
        String::new()
    }
}

pub fn builtin_common_punctuation_category(locale: &str) -> SymbolCategory {
    let name = UiLocale::from_tag(locale).pick("常用標點", "常用标点", "Common Punctuation");
    let items: Vec<String> = [
        "，", "。", "、", "；", "：", "？", "！", "「", "」", "『", "』", "（", "）",
        "【", "】", "《", "》", "〈", "〉", "……", "——", "・", "～", "－", "＋", "＝",
        "※", "★", "☆", "●", "○", "→", "←",
    ]
    .iter()
    .map(|s| s.to_string())
    .collect();
    let labels = items.clone();
    SymbolCategory {
        name: name.to_string(),
        is_button_list: true,
        items,
        labels,
    }
}

pub fn parse_canned_categories_from_xml_for_locale(xml: &str, locale: &str) -> Vec<SymbolCategory> {
    let mut out = Vec::new();
    if xml.is_empty() {
        return out;
    }
    let Ok(root) = parse_plist_str(xml) else {
        return out;
    };
    let Some(msgs) = root.get("CannedMessages").and_then(|v| v.as_array()) else {
        return out;
    };
    for cat_val in msgs {
        let Some(cat_dict) = cat_val.as_dict() else {
            continue;
        };
        let name_str = match cat_dict.get("Name") {
            Some(PlistValue::String(s)) => s.clone(),
            Some(PlistValue::Dict(d)) => {
                let picked = match UiLocale::from_tag(locale) {
                    UiLocale::En => d.get(locale).or_else(|| d.get("en")),
                    UiLocale::ZhCn => d
                        .get(locale)
                        .or_else(|| d.get("zh_CN"))
                        .or_else(|| d.get("zh-CN"))
                        .or_else(|| d.get("zh_HK"))
                        .or_else(|| d.get("zh_TW")),
                    UiLocale::ZhHk => d
                        .get(locale)
                        .or_else(|| d.get("zh_HK"))
                        .or_else(|| d.get("zh-HK"))
                        .or_else(|| d.get("zh_TW")),
                };
                let raw_name = picked
                    .or_else(|| d.get("en"))
                    .or_else(|| d.get("zh_TW"))
                    .and_then(|v| v.as_str())
                    .unwrap_or("");
                if raw_name == "Commmon" {
                    "Common".to_string()
                } else {
                    raw_name.to_string()
                }
            }
            _ => String::new(),
        };
        if name_str.is_empty() {
            continue;
        }
        let items_arr = cat_dict
            .get("Buttons")
            .or_else(|| cat_dict.get("Messages"))
            .and_then(|v| v.as_array());
        let Some(items_arr) = items_arr else {
            continue;
        };
        let is_btn = cat_dict
            .get("IsSymbolButtonList")
            .or_else(|| cat_dict.get("IsButtonList"))
            .and_then(|v| v.as_str())
            .map(|s| s.eq_ignore_ascii_case("true"))
            .unwrap_or(false);
        let mut items = Vec::new();
        let mut labels = Vec::new();
        for iv in items_arr {
            match iv {
                PlistValue::String(s) if !s.is_empty() => {
                    labels.push(s.clone());
                    items.push(s.clone());
                }
                PlistValue::Dict(d) => {
                    let val = d
                        .get("Text")
                        .or_else(|| d.get("Value"))
                        .or_else(|| d.get("Name"))
                        .and_then(|v| v.as_str())
                        .unwrap_or("");
                    let lbl = d
                        .get("Name")
                        .and_then(|v| v.as_str())
                        .filter(|s| !s.is_empty())
                        .unwrap_or(val);
                    if !val.is_empty() {
                        labels.push(lbl.to_string());
                        items.push(val.to_string());
                    }
                }
                _ => {}
            }
        }
        if !items.is_empty() {
            out.push(SymbolCategory {
                name: name_str,
                items,
                labels,
                is_button_list: is_btn,
            });
        }
    }
    out
}

#[derive(Debug, Clone)]
enum CandidateState {
    None,
    Smart(Vec<CandidateChoice>),
    Cantonese {
        choices: Vec<CantoneseCandidateChoice>,
        focused: bool,
    },
    Traditional(Vec<String>),
    Generic {
        items: Vec<String>,
        live_compose: bool,
        module_id: String,
        query_key: String,
        is_wildcard: bool,
    },
    Associated(Vec<String>),
    OneKey(Vec<(String, String)>),
}

impl CandidateState {
    fn is_visible(&self) -> bool {
        !matches!(self, Self::None)
    }

    fn total_len(&self) -> usize {
        match self {
            Self::None => 0,
            Self::Smart(v) => v.len(),
            Self::Cantonese { choices, .. } => choices.len(),
            Self::Traditional(v) => v.len(),
            Self::Generic { items, .. } => items.len(),
            Self::Associated(v) => v.len(),
            Self::OneKey(v) => v.len(),
        }
    }

    fn all_texts(&self) -> Vec<String> {
        match self {
            Self::None => Vec::new(),
            Self::Smart(v) => v.iter().map(|c| c.text.clone()).collect(),
            Self::Cantonese { choices, .. } => choices.iter().map(|c| c.text.clone()).collect(),
            Self::Traditional(v) => v.clone(),
            Self::Generic { items, .. } => items.clone(),
            Self::Associated(v) => v.clone(),
            Self::OneKey(v) => v.iter().map(|(disp, _)| disp.clone()).collect(),
        }
    }
}

pub struct EngineSession {
    active_im: String,
    smart: SmartMandarinComposer,
    cantonese: SmartCantoneseComposer,
    bpmf: BopomofoReadingBuffer,
    generic_keys: Vec<char>,
    eval_mode: bool,
    eval_expr: String,
    one_key_mode: bool,
    // A settings reload must not reinterpret a command already in progress.
    active_one_key_trigger: &'static str,
    one_key_input: String,
    one_key_locked: bool,
    candidates: CandidateState,
    cand_page: usize,
    cand_highlight: usize,
    cand_sel_keys: Vec<char>,
    tooltip: String,
    beep: bool,
    committed: String,
    last_committed: String,
    state_changed: bool,
}

impl Default for EngineSession {
    fn default() -> Self {
        Self::new()
    }
}

impl EngineSession {
    pub fn new() -> Self {
        Self {
            active_im: String::new(),
            smart: SmartMandarinComposer::default(),
            cantonese: SmartCantoneseComposer::default(),
            bpmf: BopomofoReadingBuffer::new(KeyboardLayout::Standard),
            generic_keys: Vec::new(),
            eval_mode: false,
            eval_expr: String::new(),
            one_key_mode: false,
            active_one_key_trigger: "",
            one_key_input: String::new(),
            one_key_locked: false,
            candidates: CandidateState::None,
            cand_page: 0,
            cand_highlight: 0,
            cand_sel_keys: "1234567890".chars().collect(),
            tooltip: String::new(),
            beep: false,
            committed: String::new(),
            last_committed: String::new(),
            state_changed: false,
        }
    }

    pub fn activate(&mut self, rt: &mut EngineRuntime) {
        rt.check_and_reload_config_if_needed(false, false);
        self.sync_active_im(rt);
    }

    pub fn deactivate(&mut self, rt: &mut EngineRuntime) {
        self.clear();
        rt.flush_user_cache();
    }

    pub fn clear(&mut self) {
        self.smart.clear();
        self.cantonese.clear();
        self.bpmf.clear();
        self.generic_keys.clear();
        self.eval_mode = false;
        self.eval_expr.clear();
        self.one_key_mode = false;
        self.one_key_input.clear();
        self.one_key_locked = false;
        self.close_candidates();
        self.tooltip.clear();
        self.beep = false;
        self.committed.clear();
        self.state_changed = true;
    }

    pub fn residue_composing_text(&self, rt: &EngineRuntime) -> String {
        if self.eval_mode {
            return self.eval_expr.clone();
        }
        if self.one_key_mode && self.smart.is_empty() {
            return String::new();
        }
        let raw = if !self.smart.is_empty() {
            self.smart.full_text()
        } else if !self.cantonese.is_empty() {
            self.cantonese.full_text()
        } else {
            String::new()
        };
        if raw.is_empty() {
            String::new()
        } else {
            rt.convert_output_filters(&raw)
        }
    }

    pub fn is_composing(&self) -> bool {
        !self.smart.is_empty()
            || !self.cantonese.is_empty()
            || !self.bpmf.is_empty()
            || !self.generic_keys.is_empty()
            || self.eval_mode
            || self.one_key_mode
    }

    pub fn is_candidate_visible(&self) -> bool {
        self.candidates.is_visible()
    }

    fn sync_active_im(&mut self, rt: &mut EngineRuntime) {
        let primary = rt.primary_input_method();
        rt.ensure_module_plist_loaded(&primary);
        if self.active_im != primary {
            self.clear();
            self.active_im = primary.clone();
        }
        match primary.as_str() {
            "SmartCantonese" => {
                let cfg = rt.smart_cantonese_config();
                self.cantonese.set_config(
                    cfg.scheme,
                    cfg.fuzzy_lazy_sounds,
                    cfg.enable_initial_abbreviations,
                    cfg.buffer_size,
                    cfg.cursor_at_end_of_target_block,
                );
                self.cantonese.set_frequency_and_tone_options(
                    cfg.use_dynamic_frequency,
                    cfg.allow_numeric_tone_input,
                );
            }
            "SmartMandarin" => {
                let cfg = rt.smart_mandarin_config();
                self.smart.max_buffer_len = cfg.buffer_size;
                self.smart.cursor_at_end_of_target_block = cfg.cursor_at_end_of_target_block;
                if self.bpmf.layout() != cfg.layout {
                    self.bpmf.set_layout(cfg.layout);
                }
            }
            "TraditionalMandarin" => {
                let cfg = rt.traditional_mandarin_config();
                if self.bpmf.layout() != cfg.layout {
                    self.bpmf.set_layout(cfg.layout);
                }
            }
            _ => {}
        }
    }

    fn close_candidates(&mut self) {
        self.candidates = CandidateState::None;
        self.cand_page = 0;
        self.cand_highlight = 0;
    }

    fn per_page(&self) -> usize {
        self.cand_sel_keys.len().max(1)
    }

    fn page_count(&self) -> usize {
        let total = self.candidates.total_len();
        if total == 0 {
            return 0;
        }
        let pp = self.per_page();
        (total + pp - 1) / pp
    }

    fn current_page_len(&self) -> usize {
        let total = self.candidates.total_len();
        let start = self.cand_page * self.per_page();
        total.saturating_sub(start).min(self.per_page())
    }

    fn finalize_commit(&mut self, rt: &EngineRuntime, raw_text: &str) {
        if raw_text.is_empty() {
            return;
        }
        let filtered = rt.convert_output_filters(raw_text);
        self.committed.push_str(&filtered);
        if !filtered.is_empty() {
            self.last_committed = filtered.clone();
        }
        self.state_changed = true;

        // ReverseLookup tooltip if active and not matching current IM
        let tip = rt.compute_reverse_lookup_tooltip(&filtered, &self.active_im);
        if !tip.is_empty() {
            self.tooltip = tip;
        }

        // AssociatedPhrase popup if activated and nothing left in composition
        if rt.is_around_filter_activated(ASSOC_FILTER_ID)
            && !self.is_composing()
            && !self.candidates.is_visible()
        {
            if let Some(last_ch) = raw_text.chars().last() {
                if !last_ch.is_ascii() {
                    let tails = rt.lexicon.find_associated_tails(&last_ch.to_string());
                    if !tails.is_empty() {
                        self.candidates = CandidateState::Associated(tails);
                        // Honest Shift+1..9 badges (`!@#$%^&*(` rendered as `⇧1..⇧9` in CandidateWindow).
                        self.cand_sel_keys = "!@#$%^&*(".chars().collect();
                        self.cand_page = 0;
                        self.cand_highlight = 0;
                    }
                }
            }
        }
    }

    pub fn commit_direct_text(&mut self, rt: &mut EngineRuntime, text: &str) -> StepSnapshot {
        self.sync_active_im(rt);
        self.beep = false;
        self.tooltip.clear();
        self.committed.clear();
        self.state_changed = false;

        if text.is_empty() {
            return self.snapshot(rt, false);
        }
        if self.is_composing() {
            let residue = self.residue_composing_text(rt);
            self.clear();
            if !residue.is_empty() {
                self.committed.push_str(&residue);
            }
        }
        let filtered = rt.convert_output_filters(text);
        self.committed.push_str(&filtered);
        if !filtered.is_empty() {
            self.last_committed = filtered;
        }
        self.state_changed = true;
        self.snapshot(rt, true)
    }

    pub fn repeat_last_commit(&mut self, rt: &mut EngineRuntime) -> StepSnapshot {
        self.sync_active_im(rt);
        self.beep = false;
        self.tooltip.clear();
        self.committed.clear();
        self.state_changed = false;

        if self.is_composing() || self.candidates.is_visible() {
            return self.snapshot(rt, false);
        }
        if self.last_committed.is_empty() {
            self.beep = true;
            self.state_changed = true;
            return self.snapshot(rt, true);
        }
        let text = self.last_committed.clone();
        self.committed.push_str(&text);
        self.state_changed = true;
        self.snapshot(rt, true)
    }

    pub fn cancel_candidates(&mut self, rt: &mut EngineRuntime) -> StepSnapshot {
        self.sync_active_im(rt);
        self.beep = false;
        self.tooltip.clear();
        self.committed.clear();
        self.state_changed = false;

        if self.one_key_mode {
            return self.handle_ov_key(rt, KEY_ESC, 0, "");
        }
        if self.candidates.is_visible() {
            let is_generic = matches!(self.candidates, CandidateState::Generic { .. });
            self.close_candidates();
            if is_generic {
                self.generic_keys.clear();
            }
            self.state_changed = true;
            return self.snapshot(rt, true);
        }
        self.snapshot(rt, false)
    }

    pub fn change_candidate_page(
        &mut self,
        rt: &mut EngineRuntime,
        next_page: bool,
    ) -> StepSnapshot {
        self.handle_ov_key(
            rt,
            if next_page { KEY_PAGE_DOWN } else { KEY_PAGE_UP },
            0,
            "",
        )
    }

    pub fn highlight_candidate_at_global_index(
        &mut self,
        rt: &mut EngineRuntime,
        global_idx: usize,
    ) -> StepSnapshot {
        self.sync_active_im(rt);
        self.beep = false;
        self.tooltip.clear();
        self.committed.clear();
        self.state_changed = false;

        let total = self.candidates.total_len();
        if !self.candidates.is_visible() || global_idx >= total {
            return self.snapshot(rt, false);
        }
        if self.one_key_mode {
            self.one_key_locked = true;
            self.cand_sel_keys = self.one_key_sel_keys();
        }
        self.lock_generic_live_compose_if_any();
        if let CandidateState::Cantonese { focused: f, .. } = &mut self.candidates {
            *f = true;
        }
        let pp = self.per_page();
        self.cand_page = global_idx / pp;
        self.cand_highlight = global_idx % pp;
        self.state_changed = true;
        self.snapshot(rt, true)
    }

    pub fn select_candidate_at_page_index(
        &mut self,
        rt: &mut EngineRuntime,
        page_local_idx: usize,
    ) -> StepSnapshot {
        self.sync_active_im(rt);
        self.beep = false;
        self.tooltip.clear();
        self.committed.clear();
        self.state_changed = false;

        if !self.candidates.is_visible() || page_local_idx >= self.current_page_len() {
            return self.snapshot(rt, false);
        }
        let global_idx = self.cand_page * self.per_page() + page_local_idx;
        let ok = self.apply_candidate_index(rt, global_idx);
        self.snapshot(rt, ok)
    }

    fn apply_candidate_index(&mut self, rt: &mut EngineRuntime, global_idx: usize) -> bool {
        let state = std::mem::replace(&mut self.candidates, CandidateState::None);
        self.cand_page = 0;
        self.cand_highlight = 0;
        match state {
            CandidateState::None => false,
            CandidateState::Smart(choices) => {
                if let Some(choice) = choices.get(global_idx) {
                    let cfg = rt.smart_mandarin_config();
                    self.smart.apply_candidate_choice(
                        choice,
                        cfg.move_cursor_after_selection,
                        &rt.lexicon,
                        &mut rt.user_cache,
                    );
                    self.state_changed = true;
                    true
                } else {
                    false
                }
            }
            CandidateState::Cantonese { choices, focused } => {
                if let Some(choice) = choices.get(global_idx) {
                    let cfg = rt.smart_cantonese_config();
                    let was_cursor_before_end = self.cantonese.is_cursor_before_end();
                    if cfg.use_dynamic_frequency
                        && !choice.is_punctuation
                        && !choice.qstring.is_empty()
                    {
                        let db_path = rt.user_phrase_db_path();
                        user_db::record_cantonese_candidate_choice(
                            &db_path,
                            &choice.qstring,
                            &choice.text,
                            &mut rt.user_cache,
                        );
                    }
                    self.cantonese.apply_candidate_choice(
                        choice,
                        cfg.move_cursor_after_selection,
                        &rt.lexicon,
                        &mut rt.user_cache,
                    );
                    if !choice.is_punctuation
                        && !self.cantonese.is_cursor_before_end()
                        && self.cantonese.is_active_clause_all_pinned()
                    {
                        let text = self.cantonese.full_text();
                        self.cantonese.clear();
                        self.finalize_commit(rt, &text);
                        return true;
                    }
                    if !(focused && was_cursor_before_end) {
                        self.refresh_cantonese_live_candidates(rt, false);
                    }
                    self.state_changed = true;
                    true
                } else {
                    false
                }
            }
            CandidateState::Traditional(items) => {
                if let Some(ch) = items.get(global_idx) {
                    self.bpmf.clear();
                    self.finalize_commit(rt, ch);
                    true
                } else {
                    false
                }
            }
            CandidateState::Generic {
                items,
                module_id,
                query_key,
                is_wildcard,
                ..
            } => {
                if let Some(ch) = items.get(global_idx) {
                    if !is_wildcard
                        && items.len() > 1
                        && rt.generic_im_config(&module_id).use_dynamic_frequency
                    {
                        let db_path = rt.user_phrase_db_path();
                        user_db::record_generic_candidate_choice(
                            &db_path,
                            &module_id,
                            &query_key,
                            ch,
                            &mut rt.user_cache,
                        );
                    }
                    self.generic_keys.clear();
                    self.finalize_commit(rt, ch);
                    true
                } else {
                    false
                }
            }
            CandidateState::Associated(items) => {
                if let Some(tail) = items.get(global_idx) {
                    self.finalize_commit(rt, tail);
                    true
                } else {
                    false
                }
            }
            CandidateState::OneKey(items) => {
                self.one_key_mode = false;
                self.one_key_input.clear();
                self.one_key_locked = false;
                if let Some((_, commit_val)) = items.get(global_idx) {
                    self.finalize_commit(rt, commit_val);
                    true
                } else {
                    self.state_changed = true;
                    false
                }
            }
        }
    }

    pub fn handle_ov_key(
        &mut self,
        rt: &mut EngineRuntime,
        key_code: u32,
        ov_modifiers: u32,
        direct_text: &str,
    ) -> StepSnapshot {
        self.sync_active_im(rt);
        self.beep = false;
        self.tooltip.clear();
        self.committed.clear();
        self.state_changed = false;

        if (ov_modifiers & MOD_DIRECT_TEXT) != 0 && !direct_text.is_empty() {
            return self.commit_direct_text(rt, direct_text);
        }

        let ctrl = (ov_modifiers & MOD_CTRL) != 0;
        let alt = (ov_modifiers & (MOD_ALT | MOD_OPT)) != 0;
        let shift = (ov_modifiers & MOD_SHIFT) != 0;

        // Evaluator around-filter (`Ctrl+9` toggles simple arithmetic expression mode)
        if self.eval_mode {
            let handled = self.handle_evaluator_key(rt, key_code);
            return self.snapshot(rt, handled);
        }
        if self.one_key_mode {
            let handled = self.handle_one_key(rt, key_code, ov_modifiers);
            return self.snapshot(rt, handled);
        }
        // Between completed Mandarin syllables the punctuation prefix is a
        // temporary reading. Do not interrupt a partial syllable or candidate list.
        let ms_inline = self.active_im == "SmartMandarin"
            && !self.smart.is_empty() && self.bpmf.is_empty()
            && !self.smart.is_marking()
            && matches!(rt.appearance.one_key_trigger.as_str(), "ms" | "msctrl");
        if ctrl && !alt && (!self.is_composing() || ms_inline) && !self.candidates.is_visible()
            && rt.appearance.one_key_trigger == "msctrl"
            && matches!(key_code, 33 | 39 | 44 | 46 | 58 | 59 | 63 | 91 | 93)
        {
            let handled = self.handle_one_key(rt, key_code, ov_modifiers & !MOD_CTRL);
            return self.snapshot(rt, handled);
        }
        if ctrl && !alt && !shift && key_code == b'9' as u32 && !self.is_composing() {
            self.eval_mode = true;
            self.eval_expr.clear();
            self.tooltip.clear();
            self.state_changed = true;
            return self.snapshot(rt, true);
        }

        // RepeatLastCommitTextKey (`Ctrl+Alt+<key>`, default `g`) when idle
        if ctrl
            && alt
            && !self.is_composing()
            && !self.candidates.is_visible()
            && !rt.appearance.repeat_last_commit_text_key.is_empty()
            && (32..=126).contains(&key_code)
        {
            if let Some(target) = rt.appearance.repeat_last_commit_text_key.chars().next() {
                if (key_code as u8 as char).eq_ignore_ascii_case(&target) {
                    return self.repeat_last_commit(rt);
                }
            }
        }

        // Offline-first `一點通` (`OneKey`, disabled by default; opt-in via OneKeyTriggerKey) when idle
        if !ctrl
            && !alt
            && (!self.is_composing() || ms_inline)
            && !self.candidates.is_visible()
            && !rt.appearance.one_key_trigger.is_empty()
        {
            let trig_backtick =
                matches!(rt.appearance.one_key_trigger.as_str(), "`" | "ms" | "msctrl") && !shift && key_code == b'`' as u32;
            let trig_tilde = rt.appearance.one_key_trigger == "~"
                && shift
                && (key_code == b'~' as u32 || key_code == b'`' as u32);
            if trig_backtick || trig_tilde {
                self.active_one_key_trigger = match rt.appearance.one_key_trigger.as_str() {
                    "ms" => "ms",
                    "msctrl" => "msctrl",
                    "~" => "~",
                    _ => "`",
                };
                self.one_key_mode = true;
                self.one_key_input.clear();
                self.one_key_locked = false;
                if !matches!(rt.appearance.one_key_trigger.as_str(), "ms" | "msctrl") {
                    self.refresh_one_key_candidates(rt);
                }
                self.state_changed = true;
                return self.snapshot(rt, true);
            }
        }

        // Handle active candidate panel first (except live ComposeWhileTyping radical keys)
        if self.candidates.is_visible() {
            if let Some(handled) = self.handle_candidate_panel_key(rt, key_code, ov_modifiers) {
                return self.snapshot(rt, handled);
            }
        }

        let active = self.active_im.clone();
        let handled = match active.as_str() {
            "SmartCantonese" => self.handle_smart_cantonese_key(rt, key_code, ov_modifiers),
            "SmartMandarin" => self.handle_smart_mandarin_key(rt, key_code, ov_modifiers),
            "TraditionalMandarin" => {
                self.handle_traditional_mandarin_key(rt, key_code, ov_modifiers)
            }
            _ => self.handle_generic_cin_key(rt, &active, key_code, ov_modifiers),
        };
        self.snapshot(rt, handled)
    }

    fn handle_evaluator_key(&mut self, rt: &EngineRuntime, key_code: u32) -> bool {
        match key_code {
            KEY_ESC => {
                self.eval_mode = false;
                self.eval_expr.clear();
                self.state_changed = true;
                true
            }
            KEY_BACKSPACE => {
                self.eval_expr.pop();
                self.state_changed = true;
                true
            }
            KEY_RETURN | KEY_SPACE => {
                let expr = self.eval_expr.trim().to_string();
                self.eval_mode = false;
                self.eval_expr.clear();
                if let Some(val) = eval_simple_arithmetic(&expr) {
                    let s = if (val.fract()).abs() < 1e-9 {
                        format!("{}", val.round() as i64)
                    } else {
                        format!("{val}")
                    };
                    self.finalize_commit(rt, &s);
                } else {
                    self.beep = true;
                }
                self.state_changed = true;
                true
            }
            c if (32..=126).contains(&c) => {
                let ch = c as u8 as char;
                if matches!(ch, '0'..='9' | '+' | '-' | '*' | '/' | '.' | '(' | ')') {
                    self.eval_expr.push(ch);
                    self.state_changed = true;
                    true
                } else {
                    self.beep = true;
                    true
                }
            }
            _ => true,
        }
    }

    fn handle_one_key(
        &mut self,
        rt: &mut EngineRuntime,
        key_code: u32,
        ov_modifiers: u32,
    ) -> bool {
        let ctrl = (ov_modifiers & MOD_CTRL) != 0;
        let alt = (ov_modifiers & (MOD_ALT | MOD_OPT)) != 0;
        let trigger = if self.one_key_mode {
            self.active_one_key_trigger
        } else if rt.appearance.one_key_trigger.is_empty() {
            "`"
        } else {
            rt.appearance.one_key_trigger.as_str()
        };

        if matches!(trigger, "ms" | "msctrl") {
            if key_code == KEY_DOWN && !ctrl && !alt {
                if self.one_key_input.len() >= 5 { self.one_key_input.clear(); }
                else { self.one_key_input.push('v'); }
                self.state_changed = true;
                return true;
            }
            let index = self.one_key_input.len();
            self.one_key_input.clear();
            self.one_key_mode = false;
            self.state_changed = true;
            if key_code == KEY_ESC || key_code == KEY_BACKSPACE { return true; }
            if ctrl || alt || !(32..=126).contains(&key_code) {
                if self.active_im == "SmartMandarin" && !self.smart.is_empty() {
                    return self.handle_smart_mandarin_key(rt, key_code, ov_modifiers);
                }
                return false;
            }
            let ch = key_code as u8 as char;
            let choices = match ch {
                '[' => "［「『〖【〔", ']' => "］」』〗】〕",
                '<' => "＜〈《", '>' => "＞〉》", '.' => "。‧．",
                '-' => "－…→←—", '"' => "＂“”", '\'' => "、＇‘’",
                '`' => "`", ' ' => "　", _ => "",
            };
            let out = if !choices.is_empty() {
                choices.chars().nth(index % choices.chars().count()).unwrap()
            } else if ch.is_ascii_punctuation() || ch.is_ascii_digit() {
                char::from_u32(key_code + 0xfee0).unwrap()
            } else {
                if self.smart.is_empty() {
                    self.finalize_commit(rt, &format!("`{ch}"));
                } else {
                    self.insert_or_commit_passthrough_char(rt, '`');
                    self.insert_or_commit_passthrough_char(rt, ch);
                }
                return true;
            };
            self.insert_or_commit_passthrough_char(rt, out);
            return true;
        }

        // Double-trigger passthrough (`` `` `` -> literal `` ` ``, `~~` -> literal `~`)
        if !ctrl
            && !alt
            && self.one_key_input.is_empty()
            && !self.one_key_locked
            && (32..=126).contains(&key_code)
        {
            let ch_s = (key_code as u8 as char).to_string();
            if ch_s == trigger {
                self.one_key_mode = false;
                self.one_key_input.clear();
                self.one_key_locked = false;
                self.close_candidates();
                self.finalize_commit(rt, trigger);
                return true;
            }
        }

        let pc = self.page_count().max(1);
        let cur_len = self.current_page_len().max(1);

        match key_code {
            KEY_ESC => {
                self.one_key_mode = false;
                self.one_key_input.clear();
                self.one_key_locked = false;
                self.close_candidates();
                self.state_changed = true;
                true
            }
            KEY_BACKSPACE => {
                if self.one_key_locked {
                    self.one_key_locked = false;
                    self.refresh_one_key_candidates(rt);
                } else if self.one_key_input.pop().is_some() {
                    self.refresh_one_key_candidates(rt);
                } else {
                    self.one_key_mode = false;
                    self.close_candidates();
                }
                self.state_changed = true;
                true
            }
            KEY_RETURN => {
                if self.candidates.total_len() > 0 {
                    let global = self.cand_page * self.per_page() + self.cand_highlight;
                    return self.apply_candidate_index(rt, global);
                }
                self.beep = true;
                self.state_changed = true;
                true
            }
            KEY_SPACE => {
                let total = self.candidates.total_len();
                if total == 0 {
                    self.beep = true;
                    self.state_changed = true;
                    return true;
                }
                if !self.one_key_locked && total > 1 && !self.one_key_input.is_empty() {
                    self.one_key_locked = true;
                    self.cand_sel_keys = self.one_key_sel_keys();
                    self.tooltip.clear();
                    self.state_changed = true;
                    return true;
                }
                let global = self.cand_page * self.per_page() + self.cand_highlight;
                self.apply_candidate_index(rt, global)
            }
            KEY_DOWN => {
                if self.candidates.total_len() > 0 {
                    self.one_key_locked = true;
                    self.cand_sel_keys = self.one_key_sel_keys();
                    if self.cand_highlight + 1 < cur_len {
                        self.cand_highlight += 1;
                    } else {
                        self.cand_page = (self.cand_page + 1) % pc;
                        self.cand_highlight = 0;
                    }
                    self.state_changed = true;
                }
                true
            }
            KEY_UP => {
                if self.candidates.total_len() > 0 {
                    self.one_key_locked = true;
                    self.cand_sel_keys = self.one_key_sel_keys();
                    if self.cand_highlight > 0 {
                        self.cand_highlight -= 1;
                    } else {
                        self.cand_page = if self.cand_page == 0 {
                            pc - 1
                        } else {
                            self.cand_page - 1
                        };
                        self.cand_highlight = self.current_page_len().saturating_sub(1);
                    }
                    self.state_changed = true;
                }
                true
            }
            KEY_PAGE_DOWN | KEY_RIGHT | KEY_TAB => {
                if self.candidates.total_len() > 0 {
                    self.cand_page = (self.cand_page + 1) % pc;
                    self.cand_highlight = 0;
                    self.state_changed = true;
                }
                true
            }
            KEY_PAGE_UP | KEY_LEFT => {
                if self.candidates.total_len() > 0 {
                    self.cand_page = if self.cand_page == 0 {
                        pc - 1
                    } else {
                        self.cand_page - 1
                    };
                    self.cand_highlight = 0;
                    self.state_changed = true;
                }
                true
            }
            c if !ctrl && !alt && (33..=126).contains(&c) => {
                let ch = c as u8 as char;
                let direct_digit_pick = self.one_key_locked
                    || self.one_key_input.eq_ignore_ascii_case("d")
                    || self.one_key_input.eq_ignore_ascii_case("t");
                if direct_digit_pick && ('1'..='9').contains(&ch) {
                    let pos = (ch as u8 - b'1') as usize;
                    if pos < self.current_page_len() {
                        let global = self.cand_page * self.per_page() + pos;
                        return self.apply_candidate_index(rt, global);
                    }
                    self.beep = true;
                    self.state_changed = true;
                    return true;
                }
                if self.one_key_input.len() < 48 {
                    self.one_key_locked = false;
                    self.one_key_input.push(ch);
                    self.refresh_one_key_candidates(rt);
                    self.state_changed = true;
                } else {
                    self.beep = true;
                }
                true
            }
            _ => true,
        }
    }

    fn refresh_one_key_candidates(&mut self, rt: &EngineRuntime) {
        let q = self.one_key_input.trim();
        let mut items: Vec<(String, String)> = Vec::new();

        let (year, month, day, hour, minute, second) = win_ffi::local_date_time();
        let iso_date = format!("{year:04}-{month:02}-{day:02}");
        let hk_date = format!("{day:02}/{month:02}/{year:04}");
        let cjk_date = format!("{year:04}年{month}月{day}日");
        let slash_date = format!("{year:04}/{month:02}/{day:02}");
        let date_time = format!("{year:04}-{month:02}-{day:02} {hour:02}:{minute:02}");
        let time_str = format!("{hour:02}:{minute:02}:{second:02}");

        let ui_loc = UiLocale::from_tag(&rt.locale);
        if q.is_empty() {
            items.push((
                format!("{iso_date}  ({})", ui_loc.pick("今日日期", "今日日期", "Today")),
                iso_date,
            ));
            items.push((
                format!(
                    "{hk_date}  ({})",
                    ui_loc.pick("港式 DD/MM/YYYY", "港式 DD/MM/YYYY", "HK DD/MM/YYYY")
                ),
                hk_date,
            ));
            items.push((cjk_date.clone(), cjk_date));
            items.push((
                format!(
                    "{time_str}  ({})",
                    ui_loc.pick("現在時間", "当前时间", "Current Time")
                ),
                time_str,
            ));
            items.push((date_time.clone(), date_time));
            items.push((
                format!(
                    "‘  ({})",
                    ui_loc.pick("全形左單引號", "全角左单引号", "Left Single Quote")
                ),
                "‘".to_string(),
            ));
        } else if q.eq_ignore_ascii_case("d") {
            items.push((iso_date.clone(), iso_date));
            items.push((hk_date.clone(), hk_date));
            items.push((cjk_date.clone(), cjk_date));
            items.push((slash_date.clone(), slash_date));
            items.push((date_time.clone(), date_time));
        } else if q.eq_ignore_ascii_case("t") {
            let hhmm = format!("{hour:02}:{minute:02}");
            items.push((hhmm.clone(), hhmm));
            items.push((time_str.clone(), time_str));
            items.push((date_time.clone(), date_time));
        } else if q.chars().all(|c| c.is_ascii_digit() || c == '.') && q.chars().any(|c| c.is_ascii_digit()) {
            items = format_chinese_numerals(q);
        } else if q.starts_with('=') {
            let expr = q.strip_prefix('=').unwrap_or(q).trim();
            if let Some(val) = eval_simple_arithmetic(expr) {
                let res_str = if val.fract().abs() < 1e-9 {
                    format!("{}", val.round() as i64)
                } else {
                    format!("{val}")
                };
                items.push((res_str.clone(), res_str.clone()));
                let eq = format!("{expr}={res_str}");
                items.push((eq.clone(), eq));
                if val >= 0.0 && val.fract().abs() < 1e-9 && val <= 999_999_999_999.0 {
                    let int_s = format!("{}", val.round() as u64);
                    if let Some((fin_disp, fin_val)) = format_chinese_numerals(&int_s).into_iter().next() {
                        items.push((fin_disp, fin_val));
                    }
                }
            }
        } else if (q.starts_with('u') || q.starts_with('U')) && q.len() >= 2 {
            let hex_raw = &q[1..];
            let hex = hex_raw.strip_prefix('+').unwrap_or(hex_raw);
            if !hex.is_empty() && hex.len() <= 6 && hex.chars().all(|c| c.is_ascii_hexdigit()) {
                if let Ok(cp) = u32::from_str_radix(hex, 16) {
                    if cp >= 0x20 {
                        if let Some(ch) = char::from_u32(cp) {
                            let s = ch.to_string();
                            items.push((format!("{s}  (U+{cp:04X})"), s));
                        }
                    }
                }
            }
        } else if (q.starts_with('y') || q.starts_with('Y')) && q.len() >= 2 {
            let canto_q = &q[1..];
            let cfg = rt.smart_cantonese_config();
            let mut probe_schemes = vec![cfg.scheme];
            for alt_sc in [
                CantoneseScheme::Yale,
                CantoneseScheme::Jyutping,
                CantoneseScheme::SidneyLau,
                CantoneseScheme::EduHK,
            ] {
                if !probe_schemes.contains(&alt_sc) {
                    probe_schemes.push(alt_sc);
                }
            }
            let mut found_texts: Vec<String> = Vec::new();
            for sc in probe_schemes {
                let mut probe = SmartCantoneseComposer::new(
                    sc,
                    cfg.fuzzy_lazy_sounds,
                    cfg.enable_initial_abbreviations,
                    24,
                    true,
                );
                for ch in canto_q.chars() {
                    if ch.is_ascii_alphanumeric() || ch == '\'' {
                        probe.insert_key_char(ch, &rt.lexicon, &rt.user_cache);
                    }
                }
                let decoded = probe.full_text();
                if !decoded.is_empty() && !probe.has_incomplete_tail() && !found_texts.contains(&decoded) {
                    found_texts.push(decoded);
                }
                for cand in probe.collect_candidates(&rt.lexicon, &rt.user_cache) {
                    if !cand.text.is_empty() && !found_texts.contains(&cand.text) {
                        found_texts.push(cand.text);
                        if found_texts.len() >= 18 {
                            break;
                        }
                    }
                }
                if !found_texts.is_empty() {
                    break;
                }
            }
            let cj5 = rt.lookup_cin_table("Generic-cj5-hk-cin");
            let cj3 = rt.lookup_cin_table("Generic-cj-cin");
            let st5 = rt.lookup_cin_table("Generic-stroke5-cin");
            let lbl_yale = ui_loc.pick("耶魯", "耶鲁", "Yale");
            let lbl_jp = ui_loc.pick("粵拼", "粤拼", "Jyutping");
            let lbl_cj = ui_loc.pick("倉頡", "仓颉", "Cangjie");
            let lbl_st5 = ui_loc.pick("五筆畫", "五笔画", "5-Stroke");
            let lbl_canto = ui_loc.pick("粵語", "粤语", "Cantonese");
            for cand_text in found_texts.into_iter().take(18) {
                let mut meta = Vec::new();
                if cand_text.chars().count() == 1 {
                    let rds = cantonese::lookup_cantonese_readings(&rt.lexicon, &cand_text);
                    if !rds.is_empty() {
                        meta.push(format!("{lbl_yale}:{}", cantonese::format_reverse_lookup_yale(&rds[..rds.len().min(2)])));
                        meta.push(format!("{lbl_jp}:{}", cantonese::format_reverse_lookup_jyutping(&rds[..rds.len().min(2)])));
                    }
                } else {
                    let mut yale_parts = Vec::new();
                    let mut jp_parts = Vec::new();
                    for ch in cand_text.chars() {
                        let cs = ch.to_string();
                        let rds = cantonese::lookup_cantonese_readings(&rt.lexicon, &cs);
                        if let Some(&first) = rds.first() {
                            yale_parts.push(cantonese::jyutping_to_yale_diacritic(first));
                            jp_parts.push(first.to_string());
                        }
                    }
                    if !yale_parts.is_empty() {
                        meta.push(format!("{lbl_yale}:{}", yale_parts.join(" ")));
                        meta.push(format!("{lbl_jp}:{}", jp_parts.join(" ")));
                    }
                }
                if let Some(tbl) = cj5.as_ref().or(cj3.as_ref()) {
                    let rads = tbl.reverse_lookup_radicals(&cand_text);
                    if !rads.is_empty() {
                        meta.push(format!("{lbl_cj}:{}", rads[0]));
                    }
                }
                if let Some(ref tbl) = st5 {
                    let rads = tbl.reverse_lookup_radicals(&cand_text);
                    if !rads.is_empty() {
                        meta.push(format!("{lbl_st5}:{}", rads[0]));
                    }
                }
                let label = if meta.is_empty() {
                    format!("{cand_text}  [{lbl_canto}:{canto_q}]")
                } else {
                    format!("{cand_text}  [{}]", meta.join(" · "))
                };
                items.push((label, cand_text));
            }
        } else if (q.starts_with('b') || q.starts_with('B')) && q.len() >= 2 {
            let keys = &q[1..];
            let layout = rt.smart_mandarin_config().layout;
            let mut syl = layout.syllable_from_key_sequence(keys);
            if syl.is_empty() && layout != KeyboardLayout::Standard {
                syl = KeyboardLayout::Standard.syllable_from_key_sequence(keys);
            }
            if !syl.is_empty() {
                let abs = syl.absolute_order_string();
                let bpmf = syl.composed_string();
                let mut chars = rt.lexicon.find_bpmf_chars(&abs);
                if chars.is_empty() {
                    chars = rt
                        .lexicon
                        .find_unigrams(&abs)
                        .into_iter()
                        .map(|h| h.value.to_string())
                        .collect();
                }
                let cj = rt.lookup_cin_table("Generic-cj-cin");
                let simp = rt.lookup_cin_table("Generic-simplex-cin");
                let lbl_bpmf = ui_loc.pick("注音", "注音", "Bopomofo");
                let lbl_cj = ui_loc.pick("倉頡", "仓颉", "Cangjie");
                let lbl_simp = ui_loc.pick("速成", "速成", "Quick");
                for ch in chars.into_iter().take(18) {
                    let mut meta = Vec::new();
                    for cin in rt.user_cins.values() {
                        let rads = cin.reverse_lookup_radicals(&ch);
                        if !rads.is_empty() {
                            meta.push(format!("{}:{}", cin.localized_name(&rt.locale), rads[0]));
                        }
                    }
                    meta.push(format!("{lbl_bpmf}:{bpmf}"));
                    if let Some(ref tbl) = cj {
                        let rads = tbl.reverse_lookup_radicals(&ch);
                        if !rads.is_empty() {
                            meta.push(format!("{lbl_cj}:{}", rads[0]));
                        }
                    }
                    if let Some(ref tbl) = simp {
                        let rads = tbl.reverse_lookup_radicals(&ch);
                        if !rads.is_empty() {
                            meta.push(format!("{lbl_simp}:{}", rads[0]));
                        }
                    }
                    items.push((format!("{ch}  [{}]", meta.join(" · ")), ch));
                }
            }
        } else if (q.starts_with('c') || q.starts_with('C')) && q.len() >= 2 {
            let raw_rad_keys = &q[1..];
            let has_wc = raw_rad_keys.contains('?') || raw_rad_keys.contains('*');
            let mut found_chars: Vec<String> = Vec::new();
            let lookup_cin = |cin: &CinTable, key: &str| -> Vec<String> {
                if has_wc {
                    cin.lookup_wildcard(key, Some('?'), Some('*'), 27)
                } else {
                    cin.lookup_exact(key)
                }
            };
            if let Some(active_cin) = rt.lookup_cin_table(&self.active_im) {
                let norm_key =
                    EngineRuntime::normalize_generic_query_key(&self.active_im, &active_cin, raw_rad_keys);
                found_chars = lookup_cin(&active_cin, &norm_key);
            }
            if found_chars.is_empty() {
                for cin in rt.user_cins.values() {
                    let hits = lookup_cin(cin, raw_rad_keys);
                    if !hits.is_empty() {
                        found_chars = hits;
                        break;
                    }
                }
            }
            if found_chars.is_empty() {
                if let Some(cj5) = rt.lookup_cin_table("Generic-cj5-hk-cin") {
                    found_chars = lookup_cin(&cj5, raw_rad_keys);
                }
            }
            if found_chars.is_empty() {
                if let Some(cj) = rt.lookup_cin_table("Generic-cj-cin") {
                    found_chars = lookup_cin(&cj, raw_rad_keys);
                }
            }
            let cj = rt.lookup_cin_table("Generic-cj-cin");
            let simp = rt.lookup_cin_table("Generic-simplex-cin");
            let lbl_cj = ui_loc.pick("倉頡", "仓颉", "Cangjie");
            let lbl_simp = ui_loc.pick("速成", "速成", "Quick");
            let lbl_bpmf = ui_loc.pick("注音", "注音", "Bopomofo");
            let lbl_rads = ui_loc.pick("字根", "字根", "Radicals");
            for ch in found_chars.into_iter().take(18) {
                let mut meta = Vec::new();
                for cin in rt.user_cins.values() {
                    let rads = cin.reverse_lookup_radicals(&ch);
                    if !rads.is_empty() {
                        meta.push(format!("{}:{}", cin.localized_name(&rt.locale), rads[0]));
                    }
                }
                if let Some(ref tbl) = cj {
                    let rads = tbl.reverse_lookup_radicals(&ch);
                    if !rads.is_empty() {
                        meta.push(format!("{lbl_cj}:{}", rads[0]));
                    }
                }
                if let Some(ref tbl) = simp {
                    let rads = tbl.reverse_lookup_radicals(&ch);
                    if !rads.is_empty() {
                        meta.push(format!("{lbl_simp}:{}", rads[0]));
                    }
                }
                let mut readings = Vec::new();
                for k in rt.lexicon.find_bpmf_keys_for_char(&ch) {
                    let comp = BopomofoSyllable::from_absolute_order_string(&k).composed_string();
                    if !comp.is_empty() && !readings.contains(&comp) {
                        readings.push(comp);
                    }
                }
                if !readings.is_empty() && meta.is_empty() {
                    meta.push(format!("{lbl_bpmf}:{}", readings.join("/")));
                }
                let label = if meta.is_empty() {
                    format!("{ch}  [{lbl_rads}:{raw_rad_keys}]")
                } else {
                    format!("{ch}  [{}]", meta.join(" · "))
                };
                items.push((label, ch));
            }
        } else if q
            .chars()
            .all(|c| c.is_ascii_digit() || matches!(c, '+' | '-' | '*' | '/' | '.' | '(' | ')' | ' '))
            && q.chars().any(|c| matches!(c, '+' | '-' | '*' | '/'))
            && q.chars().any(|c| c.is_ascii_digit())
        {
            let expr = q.trim();
            if let Some(val) = eval_simple_arithmetic(expr) {
                let res_str = if val.fract().abs() < 1e-9 {
                    format!("{}", val.round() as i64)
                } else {
                    format!("{val}")
                };
                items.push((res_str.clone(), res_str.clone()));
                let eq = format!("{expr}={res_str}");
                items.push((eq.clone(), eq));
                if val >= 0.0 && val.fract().abs() < 1e-9 && val <= 999_999_999_999.0 {
                    let int_s = format!("{}", val.round() as u64);
                    if let Some((fin_disp, fin_val)) = format_chinese_numerals(&int_s).into_iter().next() {
                        items.push((fin_disp, fin_val));
                    }
                }
            }
        }

        self.tooltip.clear();
        if items.is_empty() {
            self.close_candidates();
        } else {
            self.candidates = CandidateState::OneKey(items);
            self.cand_sel_keys = self.one_key_sel_keys();
            self.cand_page = 0;
            self.cand_highlight = 0;
        }
    }

    fn one_key_sel_keys(&self) -> Vec<char> {
        let direct_digits = self.one_key_locked
            || self.one_key_input.eq_ignore_ascii_case("d")
            || self.one_key_input.eq_ignore_ascii_case("t");
        if direct_digits {
            "123456789".chars().collect()
        } else {
            // Honest bullet markers while digits route to cheque/math input (locked on Down/Up or Space).
            vec!['·'; 9]
        }
    }

    fn lock_generic_live_compose_if_any(&mut self) {
        if let CandidateState::Generic {
            live_compose: lc, ..
        } = &mut self.candidates
        {
            *lc = false;
        }
    }

    fn handle_candidate_panel_key(
        &mut self,
        rt: &mut EngineRuntime,
        key_code: u32,
        ov_modifiers: u32,
    ) -> Option<bool> {
        let ctrl = (ov_modifiers & MOD_CTRL) != 0;
        let alt = (ov_modifiers & (MOD_ALT | MOD_OPT)) != 0;
        let shift = (ov_modifiers & MOD_SHIFT) != 0;

        // AssociatedPhrase requires Shift+1..9 to pick and supports paging (`PageDown`/`PageUp`/`Up`/`Down`/wheel);
        // any other typing key dismisses cleanly and passes through.
        if matches!(self.candidates, CandidateState::Associated(_)) {
            let pc = self.page_count().max(1);
            let cur_len = self.current_page_len().max(1);
            let horizontal = rt.appearance.horizontal_candidate_panel;
            match key_code {
                KEY_ESC => {
                    self.close_candidates();
                    self.state_changed = true;
                    return Some(true);
                }
                KEY_PAGE_DOWN => {
                    self.cand_page = (self.cand_page + 1) % pc;
                    self.cand_highlight = 0;
                    self.state_changed = true;
                    return Some(true);
                }
                KEY_PAGE_UP => {
                    self.cand_page = if self.cand_page == 0 {
                        pc - 1
                    } else {
                        self.cand_page - 1
                    };
                    self.cand_highlight = 0;
                    self.state_changed = true;
                    return Some(true);
                }
                KEY_DOWN if !ctrl && !alt => {
                    if horizontal {
                        self.cand_page = (self.cand_page + 1) % pc;
                        self.cand_highlight = 0;
                    } else if self.cand_highlight + 1 < cur_len {
                        self.cand_highlight += 1;
                    } else {
                        self.cand_page = (self.cand_page + 1) % pc;
                        self.cand_highlight = 0;
                    }
                    self.state_changed = true;
                    return Some(true);
                }
                KEY_UP if !ctrl && !alt => {
                    if horizontal {
                        self.cand_page = if self.cand_page == 0 {
                            pc - 1
                        } else {
                            self.cand_page - 1
                        };
                        self.cand_highlight = 0;
                    } else if self.cand_highlight > 0 {
                        self.cand_highlight -= 1;
                    } else {
                        self.cand_page = if self.cand_page == 0 {
                            pc - 1
                        } else {
                            self.cand_page - 1
                        };
                        self.cand_highlight = self.current_page_len().saturating_sub(1);
                    }
                    self.state_changed = true;
                    return Some(true);
                }
                _ => {}
            }
            if shift && !ctrl && !alt {
                let digit_idx = match key_code as u8 as char {
                    '!' | '1' => Some(0),
                    '@' | '2' => Some(1),
                    '#' | '3' => Some(2),
                    '$' | '4' => Some(3),
                    '%' | '5' => Some(4),
                    '^' | '6' => Some(5),
                    '&' | '7' => Some(6),
                    '*' | '8' => Some(7),
                    '(' | '9' => Some(8),
                    _ => None,
                };
                if let Some(idx) = digit_idx {
                    if idx < self.current_page_len() {
                        let global = self.cand_page * self.per_page() + idx;
                        let ok = self.apply_candidate_index(rt, global);
                        return Some(ok);
                    }
                }
            }
            // Dismiss associated phrase popup and let the key be processed normally.
            self.close_candidates();
            return None;
        }

        // In SmartCantonese, candidates stay live and non-modal during typing (like rime-cantonese,
        // TypeDuck, and macOS Cantonese): 1..9, 0 select immediately, Space pages (default) or sends
        // per user setting, `-`/`=`/`PgUp`/`PgDn` page, while letters, Backspace, arrows, Tab, and
        // HK punctuation flow seamlessly.
        if let CandidateState::Cantonese { focused, .. } = &self.candidates {
            let is_focused = *focused;
            return self.handle_cantonese_candidate_panel_key(
                rt,
                key_code,
                ov_modifiers,
                is_focused,
            );
        }

        // In Generic .cin candidate panels, plain Backspace edits the reading buffer directly
        // and re-composes when ComposeWhileTyping is enabled (matching OVIMGeneric.cpp:564-568).
        if matches!(self.candidates, CandidateState::Generic { .. })
            && key_code == KEY_BACKSPACE
            && !ctrl
            && !alt
        {
            return None;
        }

        let horizontal = rt.appearance.horizontal_candidate_panel;
        let pc = self.page_count().max(1);
        let cur_len = self.current_page_len().max(1);

        match key_code {
            KEY_ESC => {
                let is_generic = matches!(self.candidates, CandidateState::Generic { .. });
                self.close_candidates();
                if is_generic {
                    self.generic_keys.clear();
                }
                self.state_changed = true;
                Some(true)
            }
            KEY_RETURN => {
                let global = self.cand_page * self.per_page() + self.cand_highlight;
                Some(self.apply_candidate_index(rt, global))
            }
            KEY_SPACE => match &self.candidates {
                CandidateState::Smart(_) => {
                    if rt.smart_mandarin_config().use_space_as_first_candidate {
                        let global = self.cand_page * self.per_page() + self.cand_highlight;
                        Some(self.apply_candidate_index(rt, global))
                    } else {
                        if pc > 1 {
                            self.cand_page = (self.cand_page + 1) % pc;
                            self.cand_highlight = 0;
                        }
                        self.state_changed = true;
                        Some(true)
                    }
                }
                CandidateState::Generic {
                    items,
                    live_compose,
                    module_id,
                    ..
                } => {
                    let is_stroke5 = module_id.eq_ignore_ascii_case("Generic-stroke5-cin");
                    let single_item = items.len() == 1;
                    let is_live = *live_compose;
                    let send_first_one_page =
                        rt.generic_im_config(module_id).send_first_with_space_one_page;
                    if (is_live && is_stroke5) || (is_live && single_item) {
                        let global = self.cand_page * self.per_page() + self.cand_highlight;
                        Some(self.apply_candidate_index(rt, global))
                    } else if self.cand_sel_keys.first() == Some(&' ') {
                        let global = self.cand_page * self.per_page();
                        Some(self.apply_candidate_index(rt, global))
                    } else if pc == 1 && !is_live && send_first_one_page {
                        let global = self.cand_page * self.per_page() + self.cand_highlight;
                        Some(self.apply_candidate_index(rt, global))
                    } else if pc == 1 {
                        // Lock a multi-candidate live list on Space (like OVIMGeneric) and preserve
                        // current highlight when already locked on a single-page list.
                        self.lock_generic_live_compose_if_any();
                        self.state_changed = true;
                        Some(true)
                    } else {
                        self.lock_generic_live_compose_if_any();
                        self.cand_page = (self.cand_page + 1) % pc;
                        self.cand_highlight = 0;
                        self.state_changed = true;
                        Some(true)
                    }
                }
                _ => {
                    if pc > 1 {
                        self.cand_page = (self.cand_page + 1) % pc;
                        self.cand_highlight = 0;
                    }
                    self.state_changed = true;
                    Some(true)
                }
            },
            KEY_PAGE_DOWN | KEY_TAB => {
                self.lock_generic_live_compose_if_any();
                self.cand_page = (self.cand_page + 1) % pc;
                self.cand_highlight = 0;
                self.state_changed = true;
                Some(true)
            }
            KEY_PAGE_UP => {
                self.lock_generic_live_compose_if_any();
                self.cand_page = if self.cand_page == 0 {
                    pc - 1
                } else {
                    self.cand_page - 1
                };
                self.cand_highlight = 0;
                self.state_changed = true;
                Some(true)
            }
            KEY_DOWN => {
                self.lock_generic_live_compose_if_any();
                if horizontal {
                    self.cand_page = (self.cand_page + 1) % pc;
                    self.cand_highlight = 0;
                } else if self.cand_highlight + 1 < cur_len {
                    self.cand_highlight += 1;
                } else {
                    self.cand_page = (self.cand_page + 1) % pc;
                    self.cand_highlight = 0;
                }
                self.state_changed = true;
                Some(true)
            }
            KEY_UP => {
                self.lock_generic_live_compose_if_any();
                if horizontal {
                    self.cand_page = if self.cand_page == 0 {
                        pc - 1
                    } else {
                        self.cand_page - 1
                    };
                    self.cand_highlight = 0;
                } else if self.cand_highlight > 0 {
                    self.cand_highlight -= 1;
                } else {
                    self.cand_page = if self.cand_page == 0 {
                        pc - 1
                    } else {
                        self.cand_page - 1
                    };
                    self.cand_highlight = self.current_page_len().saturating_sub(1);
                }
                self.state_changed = true;
                Some(true)
            }
            KEY_RIGHT => {
                self.lock_generic_live_compose_if_any();
                if horizontal {
                    if self.cand_highlight + 1 < cur_len {
                        self.cand_highlight += 1;
                    } else {
                        self.cand_page = (self.cand_page + 1) % pc;
                        self.cand_highlight = 0;
                    }
                } else {
                    self.cand_page = (self.cand_page + 1) % pc;
                    self.cand_highlight = 0;
                }
                self.state_changed = true;
                Some(true)
            }
            KEY_LEFT => {
                self.lock_generic_live_compose_if_any();
                if horizontal {
                    if self.cand_highlight > 0 {
                        self.cand_highlight -= 1;
                    } else {
                        self.cand_page = if self.cand_page == 0 {
                            pc - 1
                        } else {
                            self.cand_page - 1
                        };
                        self.cand_highlight = self.current_page_len().saturating_sub(1);
                    }
                } else {
                    self.cand_page = if self.cand_page == 0 {
                        pc - 1
                    } else {
                        self.cand_page - 1
                    };
                    self.cand_highlight = 0;
                }
                self.state_changed = true;
                Some(true)
            }
            KEY_DELETE => Some(self.handle_candidate_delete_or_exclude(rt)),
            KEY_BACKSPACE if ctrl && !alt => Some(self.handle_candidate_delete_or_exclude(rt)),
            KEY_BACKSPACE => {
                self.close_candidates();
                self.state_changed = true;
                Some(true)
            }
            c if !ctrl && !alt && (33..=126).contains(&c) => {
                let raw_ch = c as u8 as char;
                let ch = raw_ch.to_ascii_lowercase();
                // Inspect Generic .cin metadata before selkey matching so:
                // 1) Shift + Alpha commits lowercase English in case-insensitive tables even when
                //    `%selkey` contains alphabetic keys (e.g. `%selkey asdfghjkl`), and
                // 2) Case-sensitive `%keep_key_case` tables do not fold shifted uppercase radicals
                //    onto lowercase alphabetic `%selkey` characters.
                let generic_cin = if let CandidateState::Generic { module_id, .. } = &self.candidates
                {
                    rt.lookup_cin_table(module_id)
                } else {
                    None
                };
                if let Some(ref cin) = generic_cin {
                    if shift && raw_ch.is_ascii_alphabetic() && !cin.case_sensitive {
                        return None;
                    }
                    // When a live ComposeWhileTyping custom table has a longer radical key starting
                    // with `generic_keys + key` (e.g. `a` -> `甲` and `a0` -> `乙`), let the key
                    // extend the live reading instead of being hijacked by a matching selection key
                    // such as `0`. Locked panels (`live_compose == false`) keep selection keys active.
                    if let CandidateState::Generic {
                        live_compose: true,
                        module_id,
                        ..
                    } = &self.candidates
                    {
                        let cfg = rt.generic_im_config(module_id);
                        let allow_radical =
                            !shift || !raw_ch.is_ascii_alphabetic() || cin.case_sensitive;
                        if allow_radical
                            && self.generic_keys.len() < cfg.max_radical_length
                            && cin.is_valid_key(
                                raw_ch,
                                cfg.match_one_char,
                                cfg.match_zero_or_more_char,
                            )
                        {
                            let mut next_prefix =
                                String::with_capacity(self.generic_keys.len() + 1);
                            for &gk in &self.generic_keys {
                                next_prefix.push(gk);
                            }
                            next_prefix.push(if cin.case_sensitive { raw_ch } else { ch });
                            if cin.has_key_with_prefix(&next_prefix) {
                                return None;
                            }
                        }
                    }
                }
                let generic_case_sensitive = generic_cin
                    .as_ref()
                    .map(|cin| cin.case_sensitive)
                    .unwrap_or(false);
                let exact_sel_match =
                    (shift && raw_ch.is_ascii_alphabetic()) || generic_case_sensitive;
                if let Some(pos) = self.cand_sel_keys.iter().position(|k| {
                    *k != ' '
                        && if exact_sel_match {
                            *k == raw_ch
                        } else {
                            k.to_ascii_lowercase() == ch
                        }
                }) {
                    if pos < self.current_page_len() {
                        let global = self.cand_page * self.per_page() + pos;
                        return Some(self.apply_candidate_index(rt, global));
                    }
                    self.beep = true;
                    return Some(true);
                }
                // For Generic .cin candidate panels: valid radical keys either continue
                // live ComposeWhileTyping or auto-commit the highlighted candidate and start
                // the next composition (matching `OVIMGenericContext::candidateNonPanelKeyReceived`).
                if let CandidateState::Generic {
                    live_compose,
                    module_id,
                    ..
                } = &self.candidates
                {
                    let live = *live_compose;
                    let mod_id = module_id.clone();
                    if let Some(cin) = generic_cin {
                        let cfg = rt.generic_im_config(&mod_id);
                        let allow_radical =
                            !shift || !raw_ch.is_ascii_alphabetic() || cin.case_sensitive;
                        if allow_radical
                            && cin.is_valid_key(
                                raw_ch,
                                cfg.match_one_char,
                                cfg.match_zero_or_more_char,
                            )
                        {
                            if live && self.generic_keys.len() < cfg.max_radical_length {
                                return None;
                            }
                            let global = self.cand_page * self.per_page() + self.cand_highlight;
                            let _ = self.apply_candidate_index(rt, global);
                            // Dismiss any AssociatedPhrase popup triggered by finalize_commit
                            // before falling through to compose the newly typed radical key.
                            self.close_candidates();
                            return None;
                        }
                    }
                    // Auto-commit highlighted candidate + Chinese/override punctuation while Generic
                    // candidate panel is open so 80-WPM Quick/Cangjie flow never stalls on a beep.
                    if !matches!(raw_ch, '<' | '>') || pc <= 1 {
                        let active_cfg = rt.generic_im_config(&self.active_im);
                        if let Some(punct) = Self::generic_punctuation_for_key(rt, &active_cfg, raw_ch) {
                            let start_len = self.committed.len();
                            let global = self.cand_page * self.per_page() + self.cand_highlight;
                            let _ = self.apply_candidate_index(rt, global);
                            self.close_candidates();
                            self.finalize_commit(rt, &punct);
                            if self.committed.len() > start_len {
                                self.last_committed = self.committed[start_len..].to_string();
                            }
                            return Some(true);
                        }
                    }
                }
                // Home-row candidate paging: `<` / `>` across all panels (not claimed by selkey or .cin radical),
                // plus unshifted `,` / `.` in Mandarin candidate panels.
                let is_mandarin_cand = matches!(
                    self.candidates,
                    CandidateState::Smart(_) | CandidateState::Traditional(_)
                );
                if raw_ch == '<' || (is_mandarin_cand && raw_ch == ',') {
                    self.cand_page = if self.cand_page == 0 {
                        pc - 1
                    } else {
                        self.cand_page - 1
                    };
                    self.cand_highlight = 0;
                    self.state_changed = true;
                    return Some(true);
                }
                if raw_ch == '>' || (is_mandarin_cand && raw_ch == '.') {
                    self.cand_page = (self.cand_page + 1) % pc;
                    self.cand_highlight = 0;
                    self.state_changed = true;
                    return Some(true);
                }
                // Unrecognized key while candidate panel is open: consume with beep to match OpenVanilla modal panel.
                self.beep = true;
                Some(true)
            }
            c if ctrl && !alt && (33..=126).contains(&c) => {
                if matches!(self.candidates, CandidateState::Generic { .. }) {
                    let ch = c as u8 as char;
                    if let Some(punct_q) = self.resolve_smart_punctuation_key(
                        rt,
                        KeyboardLayout::Standard,
                        ch,
                        true,
                        false,
                    ) {
                        if let Some(first_punct) = rt
                            .lexicon
                            .find_unigrams(&punct_q)
                            .first()
                            .map(|h| h.value.to_string())
                        {
                            let start_len = self.committed.len();
                            let global = self.cand_page * self.per_page() + self.cand_highlight;
                            let _ = self.apply_candidate_index(rt, global);
                            self.close_candidates();
                            self.finalize_commit(rt, &first_punct);
                            if self.committed.len() > start_len {
                                self.last_committed = self.committed[start_len..].to_string();
                            }
                            return Some(true);
                        }
                    }
                }
                Some(true)
            }
            _ => Some(true),
        }
    }

    fn refresh_cantonese_live_candidates(&mut self, rt: &EngineRuntime, focused: bool) {
        if self.cantonese.is_empty() || self.cantonese.is_marking() {
            self.close_candidates();
            return;
        }
        if !focused
            && !self.cantonese.is_cursor_before_end()
            && self
                .cantonese
                .segments()
                .last()
                .map(|s| s.is_literal)
                .unwrap_or(false)
        {
            self.close_candidates();
            return;
        }
        let choices = self
            .cantonese
            .collect_candidates(&rt.lexicon, &rt.user_cache);
        if choices.is_empty() {
            self.close_candidates();
            return;
        }
        let cfg = rt.smart_cantonese_config();
        self.candidates = CandidateState::Cantonese { choices, focused };
        self.cand_sel_keys = cfg.selection_keys;
        self.cand_page = 0;
        self.cand_highlight = 0;
    }

    fn handle_cantonese_candidate_panel_key(
        &mut self,
        rt: &mut EngineRuntime,
        key_code: u32,
        ov_modifiers: u32,
        focused: bool,
    ) -> Option<bool> {
        let ctrl = (ov_modifiers & MOD_CTRL) != 0;
        let alt = (ov_modifiers & (MOD_ALT | MOD_OPT)) != 0;
        let shift = (ov_modifiers & MOD_SHIFT) != 0;
        let numlock = (ov_modifiers & MOD_NUMLOCK) != 0;
        let horizontal = rt.appearance.horizontal_candidate_panel;
        let pc = self.page_count().max(1);
        let cur_len = self.current_page_len().max(1);

        if ctrl || alt {
            if ctrl && !alt && key_code == KEY_BACKSPACE {
                return Some(self.handle_candidate_delete_or_exclude(rt));
            }
            return None;
        }
        if numlock && (33..=126).contains(&key_code) {
            return None;
        }

        match key_code {
            KEY_ESC => {
                if focused {
                    self.close_candidates();
                    self.state_changed = true;
                    Some(true)
                } else {
                    self.close_candidates();
                    None
                }
            }
            KEY_RETURN if shift => {
                let raw = self.cantonese.raw_ascii_text();
                self.close_candidates();
                self.cantonese.clear();
                if !raw.is_empty() {
                    self.finalize_commit(rt, &raw);
                } else {
                    self.state_changed = true;
                }
                Some(true)
            }
            KEY_RETURN => {
                if focused {
                    let global = self.cand_page * self.per_page() + self.cand_highlight;
                    Some(self.apply_candidate_index(rt, global))
                } else {
                    self.close_candidates();
                    None
                }
            }
            KEY_SPACE => {
                let cfg = rt.smart_cantonese_config();
                if !cfg.use_space_as_first_candidate {
                    if let CandidateState::Cantonese { focused: f, .. } = &mut self.candidates {
                        *f = true;
                    }
                    if pc > 1 {
                        self.cand_page = (self.cand_page + 1) % pc;
                        self.cand_highlight = 0;
                    }
                    self.state_changed = true;
                    return Some(true);
                }
                if !focused
                    && (cfg.show_candidate_list_with_space || self.cantonese.is_cursor_before_end())
                {
                    if let CandidateState::Cantonese { focused: f, .. } = &mut self.candidates {
                        *f = true;
                    }
                    self.state_changed = true;
                    return Some(true);
                }
                let global = self.cand_page * self.per_page() + self.cand_highlight;
                Some(self.apply_candidate_index(rt, global))
            }
            KEY_PAGE_DOWN => {
                self.cand_page = (self.cand_page + 1) % pc;
                self.cand_highlight = 0;
                self.state_changed = true;
                Some(true)
            }
            KEY_PAGE_UP => {
                self.cand_page = if self.cand_page == 0 {
                    pc - 1
                } else {
                    self.cand_page - 1
                };
                self.cand_highlight = 0;
                self.state_changed = true;
                Some(true)
            }
            KEY_DOWN => {
                if let CandidateState::Cantonese { focused: f, .. } = &mut self.candidates {
                    *f = true;
                }
                if horizontal {
                    self.cand_page = (self.cand_page + 1) % pc;
                    self.cand_highlight = 0;
                } else if self.cand_highlight + 1 < cur_len {
                    self.cand_highlight += 1;
                } else {
                    self.cand_page = (self.cand_page + 1) % pc;
                    self.cand_highlight = 0;
                }
                self.state_changed = true;
                Some(true)
            }
            KEY_UP => {
                if let CandidateState::Cantonese { focused: f, .. } = &mut self.candidates {
                    *f = true;
                }
                if horizontal {
                    self.cand_page = if self.cand_page == 0 {
                        pc - 1
                    } else {
                        self.cand_page - 1
                    };
                    self.cand_highlight = 0;
                } else if self.cand_highlight > 0 {
                    self.cand_highlight -= 1;
                } else {
                    self.cand_page = if self.cand_page == 0 {
                        pc - 1
                    } else {
                        self.cand_page - 1
                    };
                    self.cand_highlight = self.current_page_len().saturating_sub(1);
                }
                self.state_changed = true;
                Some(true)
            }
            KEY_RIGHT if focused && !shift => {
                if horizontal {
                    if self.cand_highlight + 1 < cur_len {
                        self.cand_highlight += 1;
                    } else {
                        self.cand_page = (self.cand_page + 1) % pc;
                        self.cand_highlight = 0;
                    }
                } else {
                    self.cand_page = (self.cand_page + 1) % pc;
                    self.cand_highlight = 0;
                }
                self.state_changed = true;
                Some(true)
            }
            KEY_LEFT if focused && !shift => {
                if horizontal {
                    if self.cand_highlight > 0 {
                        self.cand_highlight -= 1;
                    } else {
                        self.cand_page = if self.cand_page == 0 {
                            pc - 1
                        } else {
                            self.cand_page - 1
                        };
                        self.cand_highlight = self.current_page_len().saturating_sub(1);
                    }
                } else {
                    self.cand_page = if self.cand_page == 0 {
                        pc - 1
                    } else {
                        self.cand_page - 1
                    };
                    self.cand_highlight = 0;
                }
                self.state_changed = true;
                Some(true)
            }
            KEY_LEFT | KEY_RIGHT | KEY_HOME | KEY_END => {
                if focused {
                    self.close_candidates();
                }
                None
            }
            KEY_TAB => {
                if focused {
                    self.cand_page = (self.cand_page + 1) % pc;
                    self.cand_highlight = 0;
                    self.state_changed = true;
                    Some(true)
                } else {
                    None
                }
            }
            KEY_DELETE => {
                if focused || !self.cantonese.is_cursor_before_end() {
                    Some(self.handle_candidate_delete_or_exclude(rt))
                } else {
                    None
                }
            }
            KEY_BACKSPACE => None,
            c if (33..=126).contains(&c) => {
                let raw_ch = c as u8 as char;
                let ch = raw_ch.to_ascii_lowercase();
                if !shift && raw_ch == '-' {
                    self.cand_page = if self.cand_page == 0 {
                        pc - 1
                    } else {
                        self.cand_page - 1
                    };
                    self.cand_highlight = 0;
                    self.state_changed = true;
                    return Some(true);
                }
                if !shift && raw_ch == '=' {
                    self.cand_page = (self.cand_page + 1) % pc;
                    self.cand_highlight = 0;
                    self.state_changed = true;
                    return Some(true);
                }
                if !shift {
                    if raw_ch.is_ascii_digit()
                        && !focused
                        && rt.smart_cantonese_config().allow_numeric_tone_input
                        && self.cantonese.can_accept_tone_digit(raw_ch)
                    {
                        return None;
                    }
                    let allow_sel = focused || !raw_ch.is_ascii_alphabetic();
                    if allow_sel {
                        if let Some(pos) = self
                            .cand_sel_keys
                            .iter()
                            .position(|k| *k != ' ' && k.to_ascii_lowercase() == ch)
                        {
                            if pos < self.current_page_len() {
                                let global = self.cand_page * self.per_page() + pos;
                                return Some(self.apply_candidate_index(rt, global));
                            }
                            self.beep = true;
                            return Some(true);
                        }
                    }
                }
                if focused {
                    if !shift && raw_ch.is_ascii_lowercase() {
                        return None;
                    }
                    if raw_ch == '<' || raw_ch == ',' {
                        self.cand_page = if self.cand_page == 0 {
                            pc - 1
                        } else {
                            self.cand_page - 1
                        };
                        self.cand_highlight = 0;
                        self.state_changed = true;
                        return Some(true);
                    }
                    if raw_ch == '>' || raw_ch == '.' {
                        self.cand_page = (self.cand_page + 1) % pc;
                        self.cand_highlight = 0;
                        self.state_changed = true;
                        return Some(true);
                    }
                    self.beep = true;
                    return Some(true);
                }
                // Live non-modal Cantonese typing: let phonetic letters, Shift+Letter, and HK punctuation pass through.
                None
            }
            _ => {
                if focused {
                    Some(true)
                } else {
                    None
                }
            }
        }
    }

    fn format_phrase_save_tooltip(
        locale: &str,
        result: user_db::InlinePhraseSaveResult,
        phrase: &str,
    ) -> String {
        let loc = UiLocale::from_tag(locale);
        match result {
            user_db::InlinePhraseSaveResult::Added => format!(
                "{}{phrase}",
                loc.pick("已新增詞彙：", "已新增词汇：", "Added phrase: ")
            ),
            user_db::InlinePhraseSaveResult::AlreadyExists => format!(
                "{}{phrase}",
                loc.pick("詞彙已存在：", "词汇已存在：", "Phrase already exists: ")
            ),
            user_db::InlinePhraseSaveResult::DbError => format!(
                "{}{phrase}",
                loc.pick(
                    "無法儲存詞彙（資料庫寫入失敗）：",
                    "无法保存词汇（数据库写入失败）：",
                    "Failed to save phrase (database write error): ",
                )
            ),
        }
    }

    fn handle_candidate_delete_or_exclude(&mut self, rt: &mut EngineRuntime) -> bool {
        let ui_loc = UiLocale::from_tag(&rt.locale);
        let global_idx = self.cand_page * self.per_page() + self.cand_highlight;
        match &self.candidates {
            CandidateState::Smart(choices) => {
                let Some(choice) = choices.get(global_idx).cloned() else {
                    self.beep = true;
                    return true;
                };
                if crate::mandarin::is_special_lexicon_key(&choice.qstring) {
                    self.beep = true;
                    self.state_changed = true;
                    return true;
                }
                if choice.span_len == 1 {
                    let same_q_count = choices
                        .iter()
                        .filter(|c| c.span_len == 1 && c.qstring == choice.qstring)
                        .count();
                    if same_q_count <= 1 {
                        self.beep = true;
                        self.tooltip = ui_loc
                            .pick(
                                "無法排斥該讀音唯一的候選字",
                                "无法排斥该读音唯一的候选字",
                                "Cannot exclude the only candidate for this reading",
                            )
                            .to_string();
                        self.state_changed = true;
                        return true;
                    }
                }
                let in_sys = rt
                    .lexicon
                    .find_unigrams(&choice.qstring)
                    .iter()
                    .any(|h| h.value == choice.text);
                let db_path = rt.user_phrase_db_path();
                let persisted = user_db::forget_or_exclude_smart_candidate(
                    &db_path,
                    &choice.qstring,
                    &choice.text,
                    in_sys,
                    &mut rt.user_cache,
                );
                self.smart
                    .unpin_matching(choice.start_slot, choice.span_len, &choice.text);
                self.smart.redecode(&rt.lexicon, &rt.user_cache);
                let new_choices = self.smart.collect_candidates(&rt.lexicon, &rt.user_cache);
                if new_choices.is_empty() {
                    self.close_candidates();
                } else {
                    self.candidates = CandidateState::Smart(new_choices);
                    let pc = self.page_count().max(1);
                    if self.cand_page >= pc {
                        self.cand_page = pc - 1;
                    }
                    let cur_len = self.current_page_len().max(1);
                    if self.cand_highlight >= cur_len {
                        self.cand_highlight = cur_len - 1;
                    }
                }
                if persisted {
                    self.tooltip = format!(
                        "{}{}",
                        ui_loc.pick(
                            "已移除／排斥候選詞：",
                            "已移除／排斥候选词：",
                            "Removed/excluded candidate: ",
                        ),
                        choice.text
                    );
                } else {
                    self.beep = true;
                    self.tooltip = format!(
                        "{}{}",
                        ui_loc.pick(
                            "已暫時移除候選詞（資料庫寫入失敗）：",
                            "已暂时移除候选词（数据库写入失败）：",
                            "Temporarily removed candidate (database write error): ",
                        ),
                        choice.text
                    );
                }
                self.state_changed = true;
                true
            }
            CandidateState::Cantonese { choices, focused } => {
                let was_focused = *focused;
                let Some(choice) = choices.get(global_idx).cloned() else {
                    self.beep = true;
                    return true;
                };
                if choice.is_punctuation || choice.qstring.is_empty() {
                    self.beep = true;
                    self.state_changed = true;
                    return true;
                }
                if choice.span_len == 1 {
                    let same_q_count = choices
                        .iter()
                        .filter(|c| c.span_len == 1 && c.qstring == choice.qstring)
                        .count();
                    if same_q_count <= 1 {
                        self.beep = true;
                        self.tooltip = ui_loc
                            .pick(
                                "無法排斥該讀音唯一的候選字",
                                "无法排斥该读音唯一的候选字",
                                "Cannot exclude the only candidate for this reading",
                            )
                            .to_string();
                        self.state_changed = true;
                        return true;
                    }
                }
                let target_q = choice.delete_qstring.as_deref().unwrap_or(&choice.qstring);
                let in_sys = rt
                    .lexicon
                    .find_unigrams(target_q)
                    .iter()
                    .any(|h| h.value == choice.text);
                let db_path = rt.user_phrase_db_path();
                let persisted = user_db::forget_or_exclude_smart_candidate(
                    &db_path,
                    target_q,
                    &choice.text,
                    in_sys,
                    &mut rt.user_cache,
                );
                self.cantonese.unpin_matching(
                    choice.entry_idx,
                    choice.raw_start,
                    choice.raw_end,
                    &choice.text,
                );
                self.cantonese.redecode(&rt.lexicon, &rt.user_cache);
                let new_choices = self
                    .cantonese
                    .collect_candidates(&rt.lexicon, &rt.user_cache);
                if new_choices.is_empty() {
                    self.close_candidates();
                } else {
                    self.candidates = CandidateState::Cantonese {
                        choices: new_choices,
                        focused: was_focused,
                    };
                    let pc = self.page_count().max(1);
                    if self.cand_page >= pc {
                        self.cand_page = pc - 1;
                    }
                    let cur_len = self.current_page_len().max(1);
                    if self.cand_highlight >= cur_len {
                        self.cand_highlight = cur_len - 1;
                    }
                }
                if persisted {
                    self.tooltip = format!(
                        "{}{}",
                        ui_loc.pick(
                            "已移除／排斥候選詞：",
                            "已移除／排斥候选词：",
                            "Removed/excluded candidate: ",
                        ),
                        choice.text
                    );
                } else {
                    self.beep = true;
                    self.tooltip = format!(
                        "{}{}",
                        ui_loc.pick(
                            "已暫時移除候選詞（資料庫寫入失敗）：",
                            "已暂时移除候选词（数据库写入失败）：",
                            "Temporarily removed candidate (database write error): ",
                        ),
                        choice.text
                    );
                }
                self.state_changed = true;
                true
            }
            CandidateState::Generic {
                items,
                live_compose,
                module_id,
                query_key,
                is_wildcard,
            } => {
                if *is_wildcard {
                    self.beep = true;
                    self.state_changed = true;
                    return true;
                }
                let Some(cand_text) = items.get(global_idx).cloned() else {
                    self.beep = true;
                    return true;
                };
                let mod_id = module_id.clone();
                let qk = query_key.clone();
                let live = *live_compose;
                let db_path = rt.user_phrase_db_path();
                let persisted = user_db::remove_generic_candidate_order(
                    &db_path,
                    &mod_id,
                    &qk,
                    &cand_text,
                    &mut rt.user_cache,
                );
                if let Some(cin) = rt.lookup_cin_table(&mod_id) {
                    let cfg = rt.generic_im_config(&mod_id);
                    let pat: String = self.generic_keys.iter().collect();
                    let limit = if live { 128 } else { 256 };
                    let (new_items, wc) =
                        rt.lookup_generic_candidates(&mod_id, &cin, &cfg, &pat, limit);
                    if new_items.is_empty() {
                        self.close_candidates();
                    } else {
                        self.candidates = CandidateState::Generic {
                            items: new_items,
                            live_compose: live,
                            module_id: mod_id,
                            query_key: qk,
                            is_wildcard: wc,
                        };
                        let pc = self.page_count().max(1);
                        if self.cand_page >= pc {
                            self.cand_page = pc - 1;
                        }
                        let cur_len = self.current_page_len().max(1);
                        if self.cand_highlight >= cur_len {
                            self.cand_highlight = cur_len - 1;
                        }
                    }
                }
                if persisted {
                    self.tooltip = format!(
                        "{}{cand_text}",
                        ui_loc.pick(
                            "已重設候選字排序：",
                            "已重置候选字排序：",
                            "Reset candidate order: ",
                        )
                    );
                } else {
                    self.beep = true;
                    self.tooltip = format!(
                        "{}{cand_text}",
                        ui_loc.pick(
                            "已暫時重設排序（資料庫寫入失敗）：",
                            "已暂时重置排序（数据库写入失败）：",
                            "Temporarily reset order (database write error): ",
                        )
                    );
                }
                self.state_changed = true;
                true
            }
            _ => {
                self.beep = true;
                self.state_changed = true;
                true
            }
        }
    }

    fn handle_smart_cantonese_key(
        &mut self,
        rt: &mut EngineRuntime,
        key_code: u32,
        ov_modifiers: u32,
    ) -> bool {
        let cfg = rt.smart_cantonese_config();
        let ctrl = (ov_modifiers & MOD_CTRL) != 0;
        let alt = (ov_modifiers & (MOD_ALT | MOD_OPT)) != 0;
        let shift = (ov_modifiers & MOD_SHIFT) != 0;
        let numlock = (ov_modifiers & MOD_NUMLOCK) != 0;

        // 1. Ctrl+0 / Ctrl+1: full punctuation list popup
        if ctrl && !alt && matches!(key_code, 48 | 49) {
            if rt.lexicon.has_unigrams("_punctuation_list") {
                let items: Vec<String> = rt
                    .lexicon
                    .find_unigrams("_punctuation_list")
                    .into_iter()
                    .map(|h| h.value.to_string())
                    .collect();
                if !items.is_empty() {
                    if !self.cantonese.is_empty() {
                        let text = self.cantonese.full_text();
                        self.cantonese.clear();
                        self.finalize_commit(rt, &text);
                    }
                    self.candidates = CandidateState::Traditional(items);
                    self.cand_sel_keys = cfg.selection_keys.clone();
                    self.cand_page = 0;
                    self.cand_highlight = 0;
                    self.state_changed = true;
                    return true;
                }
            }
            return false;
        }

        // 1b. Ctrl+2..6 while composing: 1-key quick save of the 2..6 Cantonese syllables preceding cursor
        if ctrl && !alt && !shift && (50..=54).contains(&key_code) && !self.cantonese.is_empty() {
            let span = (key_code - 48) as usize;
            if let Some((q, phrase)) = self.cantonese.quick_phrase_before_cursor(span, &rt.lexicon) {
                let db_path = rt.user_phrase_db_path();
                let res = user_db::add_user_unigram_inline(&db_path, &q, &phrase, &mut rt.user_cache);
                match res {
                    user_db::InlinePhraseSaveResult::Added
                    | user_db::InlinePhraseSaveResult::AlreadyExists => {
                        self.cantonese.pin_quick_phrase_before_cursor(span, &phrase);
                    }
                    user_db::InlinePhraseSaveResult::DbError => {
                        self.beep = true;
                    }
                }
                self.tooltip = Self::format_phrase_save_tooltip(&rt.locale, res, &phrase);
                self.cantonese.redecode(&rt.lexicon, &rt.user_cache);
                self.refresh_cantonese_live_candidates(rt, false);
                self.state_changed = true;
                return true;
            }
            self.beep = true;
            self.state_changed = true;
            return true;
        }

        // 2. Navigation / editing keys
        match key_code {
            KEY_BACKSPACE => {
                if self.cantonese.backspace(&rt.lexicon, &rt.user_cache) {
                    self.refresh_cantonese_live_candidates(rt, false);
                    self.state_changed = true;
                    return true;
                }
                return false;
            }
            KEY_DELETE => {
                if self.cantonese.delete_forward(&rt.lexicon, &rt.user_cache) {
                    self.refresh_cantonese_live_candidates(rt, false);
                    self.state_changed = true;
                    return true;
                }
                return false;
            }
            KEY_ESC => {
                if self.cantonese.is_marking() {
                    self.cantonese.cancel_mark();
                    self.refresh_cantonese_live_candidates(rt, false);
                    self.state_changed = true;
                    return true;
                }
                if !self.cantonese.is_empty() {
                    if cfg.clear_composing_text_with_esc {
                        self.cantonese.clear();
                        self.close_candidates();
                        self.state_changed = true;
                    } else {
                        self.beep = true;
                    }
                    return true;
                }
                return false;
            }
            KEY_TAB if !ctrl && !alt => {
                if !self.cantonese.is_empty() {
                    match self
                        .cantonese
                        .toggle_forced_break_at_cursor(&rt.lexicon, &rt.user_cache)
                    {
                        Some(_) => {
                            self.tooltip.clear();
                            self.refresh_cantonese_live_candidates(rt, false);
                            self.state_changed = true;
                        }
                        None => {
                            self.beep = true;
                            self.state_changed = true;
                        }
                    }
                    return true;
                }
                return false;
            }
            KEY_LEFT => {
                if !self.cantonese.is_empty() {
                    self.cantonese.move_left(shift);
                    if shift {
                        self.close_candidates();
                        self.update_cantonese_mark_tooltip(&rt.lexicon, &rt.locale);
                    } else {
                        self.refresh_cantonese_live_candidates(rt, false);
                    }
                    self.state_changed = true;
                    return true;
                }
                return false;
            }
            KEY_RIGHT => {
                if !self.cantonese.is_empty() {
                    self.cantonese.move_right(shift);
                    if shift {
                        self.close_candidates();
                        self.update_cantonese_mark_tooltip(&rt.lexicon, &rt.locale);
                    } else {
                        self.refresh_cantonese_live_candidates(rt, false);
                    }
                    self.state_changed = true;
                    return true;
                }
                return false;
            }
            KEY_HOME => {
                if !self.cantonese.is_empty() {
                    self.cantonese.move_home();
                    self.refresh_cantonese_live_candidates(rt, false);
                    self.state_changed = true;
                    return true;
                }
                return false;
            }
            KEY_END => {
                if !self.cantonese.is_empty() {
                    self.cantonese.move_end();
                    self.refresh_cantonese_live_candidates(rt, false);
                    self.state_changed = true;
                    return true;
                }
                return false;
            }
            KEY_DOWN => {
                if !self.cantonese.is_empty() {
                    self.refresh_cantonese_live_candidates(rt, true);
                    self.state_changed = true;
                    return true;
                }
                return false;
            }
            KEY_RETURN => {
                if self.cantonese.is_marking() && !shift && !ctrl && !alt {
                    if let Some((q, phrase)) = self.cantonese.marked_phrase_and_qstring(&rt.lexicon)
                    {
                        let db_path = rt.user_phrase_db_path();
                        let res = user_db::add_user_unigram_inline(
                            &db_path,
                            &q,
                            &phrase,
                            &mut rt.user_cache,
                        );
                        if matches!(res, user_db::InlinePhraseSaveResult::DbError) {
                            self.beep = true;
                        }
                        self.tooltip = Self::format_phrase_save_tooltip(&rt.locale, res, &phrase);
                        self.cantonese.cancel_mark();
                        self.cantonese.redecode(&rt.lexicon, &rt.user_cache);
                        self.refresh_cantonese_live_candidates(rt, false);
                        self.state_changed = true;
                        return true;
                    }
                    self.cantonese.cancel_mark();
                    self.refresh_cantonese_live_candidates(rt, false);
                    self.state_changed = true;
                    return true;
                }
                if self.cantonese.is_marking() {
                    self.cantonese.cancel_mark();
                }
                if !self.cantonese.is_empty() {
                    // Shift + Enter commits the raw typed ASCII (e.g. `github`, `foo.bar`);
                    // plain Enter commits the composed Chinese sentence (classic KeyKey muscle memory).
                    let text = if shift && !ctrl && !alt {
                        self.cantonese.raw_ascii_text()
                    } else {
                        self.cantonese.full_text()
                    };
                    self.cantonese.clear();
                    self.close_candidates();
                    self.finalize_commit(rt, &text);
                    return true;
                }
                return false;
            }
            KEY_SPACE => {
                if !self.cantonese.is_empty() {
                    if !cfg.use_space_as_first_candidate
                        || cfg.show_candidate_list_with_space
                        || self.cantonese.is_cursor_before_end()
                    {
                        self.refresh_cantonese_live_candidates(rt, true);
                        if self.candidates.is_visible() {
                            self.state_changed = true;
                            return true;
                        }
                    }
                    let text = self.cantonese.full_text();
                    self.cantonese.clear();
                    self.close_candidates();
                    self.finalize_commit(rt, &text);
                    return true;
                }
                return false;
            }
            _ => {}
        }

        if !(33..=126).contains(&key_code) {
            return self.is_composing();
        }
        let ch = key_code as u8 as char;

        // Numpad passthrough
        if numlock && !ctrl && !alt {
            self.insert_or_commit_cantonese_literal(rt, None, ch.to_string(), ch.to_string(), false);
            return true;
        }

        // Shift + Letter -> direct/inline English passthrough (respects ShiftKeyAlwaysCommitUppercaseCharacters)
        if shift && !ctrl && !alt && ch.is_ascii_alphabetic() {
            let out_ch = if cfg.shift_key_always_commit_uppercase {
                ch.to_ascii_uppercase()
            } else {
                ch.to_ascii_lowercase()
            };
            self.insert_or_commit_cantonese_literal(
                rt,
                None,
                out_ch.to_string(),
                ch.to_ascii_uppercase().to_string(),
                false,
            );
            return true;
        }

        // Unshifted lowercase Latin letter -> continuous Cantonese phonetic decoding + live candidates
        if !ctrl && !alt && !shift && ch.is_ascii_lowercase() {
            let ov = self
                .cantonese
                .insert_key_char(ch, &rt.lexicon, &rt.user_cache);
            if !ov.is_empty() {
                self.finalize_commit(rt, &ov);
            }
            self.refresh_cantonese_live_candidates(rt, false);
            self.state_changed = true;
            return true;
        }

        // Apostrophe `'` while composing -> explicit syllable separator
        if !ctrl && !alt && !shift && ch == '\'' && !self.cantonese.is_empty() {
            let ov = self
                .cantonese
                .insert_key_char('\'', &rt.lexicon, &rt.user_cache);
            if !ov.is_empty() {
                self.finalize_commit(rt, &ov);
            }
            self.refresh_cantonese_live_candidates(rt, false);
            self.state_changed = true;
            return true;
        }

        // Tone digit (`1..=6` for Yale/Jyutping, `1..=9` for SidneyLau/EduHK) when AllowNumericToneInput=true
        if !ctrl && !alt && !shift && ch.is_ascii_digit() {
            if cfg.allow_numeric_tone_input && self.cantonese.can_accept_tone_digit(ch) {
                let ov = self
                    .cantonese
                    .insert_key_char(ch, &rt.lexicon, &rt.user_cache);
                if !ov.is_empty() {
                    self.finalize_commit(rt, &ov);
                }
                self.refresh_cantonese_live_candidates(rt, false);
                self.state_changed = true;
                return true;
            }
            self.insert_or_commit_cantonese_literal(rt, None, ch.to_string(), ch.to_string(), false);
            return true;
        }

        // Chinese punctuation: Ctrl+punctuation (`_ctrl_*`) first, then unshifted/shifted full-width punctuation.
        if !alt {
            if ctrl {
                if let Some(punct_q) =
                    self.resolve_smart_punctuation_key(rt, KeyboardLayout::Standard, ch, true, false)
                {
                    let fb = rt
                        .lexicon
                        .find_unigrams(&punct_q)
                        .first()
                        .map(|h| h.value.to_string())
                        .unwrap_or_else(|| ch.to_string());
                    self.insert_or_commit_cantonese_literal(
                        rt,
                        Some(punct_q),
                        fb,
                        ch.to_string(),
                        true,
                    );
                    return true;
                }
                return self.is_composing();
            }
            let fw_punct: Option<(&str, &str)> = match ch {
                ',' => Some(("，", "_punctuation_<")),
                '.' => Some(("。", "_punctuation_>")),
                ';' => Some(("；", "_punctuation_;")),
                ':' => Some(("：", "_punctuation_:")),
                '?' => Some(("？", "_punctuation_?")),
                '!' => Some(("！", "_punctuation_!")),
                '(' => Some(("（", "_punctuation_(")),
                ')' => Some(("）", "_punctuation_)")),
                '[' => Some(("「", "_ctrl_[")),
                ']' => Some(("」", "_ctrl_]")),
                '{' => Some(("『", "_punctuation_{")),
                '}' => Some(("』", "_punctuation_}")),
                '<' => Some(("《", "_punctuation_{")),
                '>' => Some(("》", "_punctuation_}")),
                '\\' => Some(("、", "_punctuation_\\")),
                _ => None,
            };
            if let Some((p, pq)) = fw_punct {
                self.insert_or_commit_cantonese_literal(
                    rt,
                    Some(pq.to_string()),
                    p.to_string(),
                    ch.to_string(),
                    true,
                );
                return true;
            }
            if let Some(punct_q) =
                self.resolve_smart_punctuation_key(rt, KeyboardLayout::Standard, ch, false, false)
            {
                let fb = rt
                    .lexicon
                    .find_unigrams(&punct_q)
                    .first()
                    .map(|h| h.value.to_string())
                    .unwrap_or_else(|| ch.to_string());
                self.insert_or_commit_cantonese_literal(
                    rt,
                    Some(punct_q),
                    fb,
                    ch.to_string(),
                    true,
                );
                return true;
            }
            self.insert_or_commit_cantonese_literal(rt, None, ch.to_string(), ch.to_string(), false);
            return true;
        }

        self.is_composing()
    }

    fn update_cantonese_mark_tooltip(&mut self, lexicon: &LexiconStore, locale: &str) {
        let ui_loc = UiLocale::from_tag(locale);
        if let Some((_, phrase)) = self.cantonese.marked_phrase_and_qstring(lexicon) {
            self.tooltip = match ui_loc {
                UiLocale::ZhHk => format!("正在選取字詞組：「{phrase}」，請按 Enter 加入詞庫"),
                UiLocale::ZhCn => format!("正在选取字词组：“{phrase}”，请按 Enter 加入词库"),
                UiLocale::En => format!("Selected phrase \"{phrase}\" — press Enter to save"),
            };
        } else if let Some((_, text)) = self.cantonese.marked_preview_text() {
            self.tooltip = match ui_loc {
                UiLocale::ZhHk => format!("選取範圍：「{text}」（需 2～6 個中文字才可加入詞庫）"),
                UiLocale::ZhCn => format!("选取范围：“{text}”（需 2～6 个中文字才可加入词库）"),
                UiLocale::En => format!("Selection \"{text}\" (select 2–6 Chinese characters to save)"),
            };
        }
    }

    fn insert_or_commit_cantonese_literal(
        &mut self,
        rt: &mut EngineRuntime,
        punct_qstring: Option<String>,
        text: String,
        raw_text: String,
        is_punctuation: bool,
    ) {
        if self.cantonese.is_empty() {
            self.finalize_commit(rt, &text);
        } else {
            let q = punct_qstring
                .unwrap_or_else(|| format!("{}{text}", crate::mandarin::PASSTHRU_KEY_PREFIX));
            let ov = self.cantonese.insert_literal_slot(
                q,
                text,
                raw_text,
                is_punctuation,
                &rt.lexicon,
                &rt.user_cache,
            );
            if !ov.is_empty() {
                self.finalize_commit(rt, &ov);
            }
            self.refresh_cantonese_live_candidates(rt, false);
            self.state_changed = true;
        }
    }

    fn handle_smart_mandarin_key(
        &mut self,
        rt: &mut EngineRuntime,
        key_code: u32,
        ov_modifiers: u32,
    ) -> bool {
        let cfg = rt.smart_mandarin_config();
        let ctrl = (ov_modifiers & MOD_CTRL) != 0;
        let alt = (ov_modifiers & (MOD_ALT | MOD_OPT)) != 0;
        let shift = (ov_modifiers & MOD_SHIFT) != 0;
        let numlock = (ov_modifiers & MOD_NUMLOCK) != 0;

        // 1. Ctrl+0 / Ctrl+1: full punctuation list popup
        if ctrl && !alt && matches!(key_code, 48 | 49) {
            if self.bpmf.is_empty() {
                if rt.lexicon.has_unigrams("_punctuation_list") {
                    let ov = self.smart.insert_slot(
                        "_punctuation_list".to_string(),
                        "，".to_string(),
                        &rt.lexicon,
                        &rt.user_cache,
                    );
                    if !ov.is_empty() {
                        self.finalize_commit(rt, &ov);
                    }
                    let choices = self
                        .smart
                        .collect_candidates(&rt.lexicon, &rt.user_cache);
                    if !choices.is_empty() {
                        self.candidates = CandidateState::Smart(choices);
                        self.cand_sel_keys = cfg.selection_keys.clone();
                        self.cand_page = 0;
                        self.cand_highlight = 0;
                    }
                    self.state_changed = true;
                    return true;
                }
            }
            return false;
        }

        // 1b. Ctrl+2..6 while composing: 1-key quick save of the 2..6 syllables preceding cursor
        if ctrl && !alt && !shift && (50..=54).contains(&key_code) && !self.smart.is_empty() {
            if !self.bpmf.is_empty() {
                self.beep = true;
                self.state_changed = true;
                return true;
            }
            let span = (key_code - 48) as usize;
            if let Some((q, phrase)) = self.smart.quick_phrase_before_cursor(span) {
                let db_path = rt.user_phrase_db_path();
                let res = user_db::add_user_unigram_inline(&db_path, &q, &phrase, &mut rt.user_cache);
                match res {
                    user_db::InlinePhraseSaveResult::Added
                    | user_db::InlinePhraseSaveResult::AlreadyExists => {
                        self.smart.pin_quick_phrase_before_cursor(span, &phrase);
                    }
                    user_db::InlinePhraseSaveResult::DbError => {
                        self.beep = true;
                    }
                }
                self.tooltip = Self::format_phrase_save_tooltip(&rt.locale, res, &phrase);
                self.smart.redecode(&rt.lexicon, &rt.user_cache);
                self.state_changed = true;
                return true;
            }
            self.beep = true;
            self.state_changed = true;
            return true;
        }

        // 2. Navigation / editing keys when composing
        match key_code {
            KEY_BACKSPACE => {
                if !self.bpmf.is_empty() {
                    self.bpmf.backspace();
                    self.state_changed = true;
                    return true;
                }
                if self.smart.backspace(&rt.lexicon, &rt.user_cache) {
                    self.state_changed = true;
                    return true;
                }
                return false;
            }
            KEY_DELETE => {
                if !self.bpmf.is_empty() {
                    self.bpmf.clear();
                    self.state_changed = true;
                    return true;
                }
                if self.smart.delete_forward(&rt.lexicon, &rt.user_cache) {
                    self.state_changed = true;
                    return true;
                }
                return false;
            }
            KEY_ESC => {
                if !self.bpmf.is_empty() {
                    self.bpmf.clear();
                    self.state_changed = true;
                    return true;
                }
                if self.smart.is_marking() {
                    self.smart.cancel_mark();
                    self.state_changed = true;
                    return true;
                }
                if !self.smart.is_empty() {
                    if cfg.clear_composing_text_with_esc {
                        self.smart.clear();
                        self.state_changed = true;
                    } else {
                        self.beep = true;
                    }
                    return true;
                }
                return false;
            }
            KEY_TAB if !ctrl && !alt => {
                if !self.bpmf.is_empty() {
                    self.beep = true;
                    self.state_changed = true;
                    return true;
                }
                if !self.smart.is_empty() {
                    match self
                        .smart
                        .toggle_forced_break_at_cursor(&rt.lexicon, &rt.user_cache)
                    {
                        Some(_) => {
                            self.tooltip.clear();
                            self.state_changed = true;
                        }
                        None => {
                            self.beep = true;
                            self.state_changed = true;
                        }
                    }
                    return true;
                }
                return false;
            }
            KEY_LEFT => {
                if !self.bpmf.is_empty() {
                    return true;
                }
                if !self.smart.is_empty() {
                    self.smart.move_left(shift);
                    if shift {
                        self.update_mark_mode_tooltip(&rt.locale);
                    }
                    self.state_changed = true;
                    return true;
                }
                return false;
            }
            KEY_RIGHT => {
                if !self.bpmf.is_empty() {
                    return true;
                }
                if !self.smart.is_empty() {
                    self.smart.move_right(shift);
                    if shift {
                        self.update_mark_mode_tooltip(&rt.locale);
                    }
                    self.state_changed = true;
                    return true;
                }
                return false;
            }
            KEY_HOME => {
                if !self.smart.is_empty() {
                    self.smart.move_home();
                    self.state_changed = true;
                    return true;
                }
                return false;
            }
            KEY_END => {
                if !self.smart.is_empty() {
                    self.smart.move_end();
                    self.state_changed = true;
                    return true;
                }
                return false;
            }
            KEY_DOWN => {
                if self.bpmf.is_empty() && !self.smart.is_empty() {
                    let choices = self
                        .smart
                        .collect_candidates(&rt.lexicon, &rt.user_cache);
                    if !choices.is_empty() {
                        self.candidates = CandidateState::Smart(choices);
                        self.cand_sel_keys = cfg.selection_keys.clone();
                        self.cand_page = 0;
                        self.cand_highlight = 0;
                        self.state_changed = true;
                    }
                    return true;
                }
                return !self.bpmf.is_empty();
            }
            KEY_RETURN => {
                if !self.bpmf.is_empty() {
                    self.bpmf.clear();
                    self.state_changed = true;
                    return true;
                }
                if self.smart.is_marking() && !shift && !ctrl && !alt {
                    if let Some((q, phrase)) = self.smart.marked_phrase_and_qstring() {
                        let db_path = rt.user_phrase_db_path();
                        let res = user_db::add_user_unigram_inline(
                            &db_path,
                            &q,
                            &phrase,
                            &mut rt.user_cache,
                        );
                        if matches!(res, user_db::InlinePhraseSaveResult::DbError) {
                            self.beep = true;
                        }
                        self.tooltip = Self::format_phrase_save_tooltip(&rt.locale, res, &phrase);
                        self.smart.cancel_mark();
                        self.smart.redecode(&rt.lexicon, &rt.user_cache);
                        self.state_changed = true;
                        return true;
                    }
                    self.smart.cancel_mark();
                    self.state_changed = true;
                    return true;
                }
                if self.smart.is_marking() {
                    self.smart.cancel_mark();
                }
                if !self.smart.is_empty() {
                    let text = self.smart.full_text();
                    self.smart.clear();
                    self.finalize_commit(rt, &text);
                    return true;
                }
                return false;
            }
            KEY_SPACE => {
                if !self.bpmf.is_empty() {
                    // Tone-1 finalization
                    return self.commit_current_smart_syllable(rt);
                }
                if !self.smart.is_empty() {
                    if cfg.show_candidate_list_with_space {
                        let choices = self
                            .smart
                            .collect_candidates(&rt.lexicon, &rt.user_cache);
                        if !choices.is_empty() {
                            self.candidates = CandidateState::Smart(choices);
                            self.cand_sel_keys = cfg.selection_keys.clone();
                            self.cand_page = 0;
                            self.cand_highlight = 0;
                            self.state_changed = true;
                        }
                    } else {
                        let text = self.smart.full_text();
                        self.smart.clear();
                        self.finalize_commit(rt, &text);
                    }
                    return true;
                }
                return false;
            }
            _ => {}
        }

        // Printable ASCII keys
        if !(33..=126).contains(&key_code) {
            return self.is_composing();
        }
        let ch = key_code as u8 as char;

        // 2b. Numpad digits/operators (`MOD_NUMLOCK`) always pass through as literal ASCII
        // even in Standard Bopomofo where top-row `0..9` are phonetic keys.
        if numlock && !ctrl && !alt {
            self.finalize_or_clear_pending_bpmf(rt);
            self.insert_or_commit_passthrough_char(rt, ch);
            return true;
        }

        // 3. Hsu layout 'q' opens candidate popup when reading is empty and composer non-empty
        if !ctrl && !alt && !shift && cfg.layout == KeyboardLayout::Hsu && ch == 'q' {
            if self.bpmf.is_empty() && !self.smart.is_empty() {
                let choices = self
                    .smart
                    .collect_candidates(&rt.lexicon, &rt.user_cache);
                if !choices.is_empty() {
                    self.candidates = CandidateState::Smart(choices);
                    self.cand_sel_keys = cfg.selection_keys.clone();
                    self.cand_page = 0;
                    self.cand_highlight = 0;
                    self.state_changed = true;
                    return true;
                }
            }
        }

        // 4. Shifted / Ctrl punctuation check FIRST (preserves Shifted ASCII contract: '<' -> '，', not 'ㄝ'!)
        if ctrl || shift {
            if let Some(punct_q) = self.resolve_smart_punctuation_key(rt, cfg.layout, ch, ctrl, alt)
            {
                if !self.bpmf.is_empty() {
                    let _ = self.commit_current_smart_syllable(rt);
                }
                let fb = rt
                    .lexicon
                    .find_unigrams(&punct_q)
                    .first()
                    .map(|h| h.value.to_string())
                    .unwrap_or_else(|| ch.to_string());
                let ov = self
                    .smart
                    .insert_slot(punct_q, fb, &rt.lexicon, &rt.user_cache);
                if !ov.is_empty() {
                    self.finalize_commit(rt, &ov);
                }
                self.state_changed = true;
                return true;
            }
            // Shift + Letter in Chinese mode (when not mapped to punctuation):
            // insert inline passthrough char when composing, or direct commit when idle.
            if shift && !ctrl && !alt && ch.is_ascii_alphabetic() {
                self.finalize_or_clear_pending_bpmf(rt);
                let out_ch = if cfg.shift_key_always_commit_uppercase {
                    ch.to_ascii_uppercase()
                } else {
                    ch.to_ascii_lowercase()
                };
                self.insert_or_commit_passthrough_char(rt, out_ch);
                return true;
            }
            return self.is_composing();
        }

        // 5. Normal unshifted Bopomofo key
        if !ctrl && !alt && self.bpmf.is_valid_key(ch) {
            self.bpmf.combine_key(ch);
            if self.bpmf.has_tone_marker() {
                return self.commit_current_smart_syllable(rt);
            }
            self.state_changed = true;
            return true;
        }

        // 6. Unshifted non-Bopomofo punctuation (e.g. `[`, `]`, `'`, `=`, etc.)
        if !ctrl && !alt {
            if let Some(punct_q) = self.resolve_smart_punctuation_key(rt, cfg.layout, ch, false, false)
            {
                if !self.bpmf.is_empty() {
                    let _ = self.commit_current_smart_syllable(rt);
                }
                let fb = rt
                    .lexicon
                    .find_unigrams(&punct_q)
                    .first()
                    .map(|h| h.value.to_string())
                    .unwrap_or_else(|| ch.to_string());
                let ov = self
                    .smart
                    .insert_slot(punct_q, fb, &rt.lexicon, &rt.user_cache);
                if !ov.is_empty() {
                    self.finalize_commit(rt, &ov);
                }
                self.state_changed = true;
                return true;
            }
            // Pass unshifted non-Bopomofo digits/symbols (e.g. digits in Hsu / Pinyin) inline or directly.
            if self.bpmf.is_empty() {
                self.insert_or_commit_passthrough_char(rt, ch);
                return true;
            }
        }

        self.is_composing()
    }

    fn update_mark_mode_tooltip(&mut self, locale: &str) {
        let ui_loc = UiLocale::from_tag(locale);
        if let Some((_, phrase)) = self.smart.marked_phrase_and_qstring() {
            self.tooltip = match ui_loc {
                UiLocale::ZhHk => format!("正在選取字詞組：「{phrase}」，請按 Enter 加入詞庫"),
                UiLocale::ZhCn => format!("正在选取字词组：“{phrase}”，请按 Enter 加入词库"),
                UiLocale::En => format!("Selected phrase \"{phrase}\" — press Enter to save"),
            };
        } else if let Some((_, text)) = self.smart.marked_preview_text() {
            self.tooltip = match ui_loc {
                UiLocale::ZhHk => format!("選取範圍：「{text}」（需 2～6 個中文字才可加入詞庫）"),
                UiLocale::ZhCn => format!("选取范围：“{text}”（需 2～6 个中文字才可加入词库）"),
                UiLocale::En => format!("Selection \"{text}\" (select 2–6 Chinese characters to save)"),
            };
        }
    }

    fn finalize_or_clear_pending_bpmf(&mut self, rt: &mut EngineRuntime) {
        if self.bpmf.is_empty() {
            return;
        }
        let q = self.bpmf.absolute_order_query_string();
        if rt.lexicon.has_unigrams(&q) || rt.user_cache.unigrams.contains_key(&q) {
            let _ = self.commit_current_smart_syllable(rt);
        } else {
            self.bpmf.clear();
        }
    }

    fn insert_or_commit_passthrough_char(&mut self, rt: &mut EngineRuntime, ch: char) {
        if self.smart.is_empty() {
            self.finalize_commit(rt, &ch.to_string());
        } else {
            let ov = self
                .smart
                .insert_passthrough_char(ch, &rt.lexicon, &rt.user_cache);
            if !ov.is_empty() {
                self.finalize_commit(rt, &ov);
            }
            self.state_changed = true;
        }
    }

    fn commit_current_smart_syllable(&mut self, rt: &mut EngineRuntime) -> bool {
        let q = self.bpmf.absolute_order_query_string();
        let fallback = self.bpmf.composed_string();

        if rt.lexicon.has_unigrams(&q) || rt.user_cache.unigrams.contains_key(&q) {
            self.bpmf.clear();
            let overflow = self
                .smart
                .insert_slot(q, fallback, &rt.lexicon, &rt.user_cache);
            if !overflow.is_empty() {
                self.finalize_commit(rt, &overflow);
            }
            self.state_changed = true;
            return true;
        }

        // BopomofoCorrection (`bopomofo-correction.cin`): Zhuyinwen shorthand correction
        // maps standalone Bopomofo keys (e.g. `ㄅ` -> `不`, `吧`, ...) directly to Chinese words.
        if rt.is_around_filter_activated(BOPOMOFO_CORRECTION_FILTER_ID) {
            if let Some(corr) = rt
                .lexicon
                .system_cin("BopomofoCorrection-bopomofo-correction-cin")
            {
                let hits = corr.lookup_exact(&fallback);
                if !hits.is_empty() {
                    self.bpmf.clear();
                    if self.smart.is_empty() {
                        if hits.len() == 1 {
                            self.finalize_commit(rt, &hits[0]);
                        } else {
                            let cfg = rt.smart_mandarin_config();
                            self.candidates = CandidateState::Traditional(hits);
                            self.cand_sel_keys = cfg.selection_keys;
                            self.cand_page = 0;
                            self.cand_highlight = 0;
                            self.state_changed = true;
                        }
                    } else {
                        let overflow = self.smart.insert_slot(
                            format!("_punctuation_zhuyin_{fallback}"),
                            hits[0].clone(),
                            &rt.lexicon,
                            &rt.user_cache,
                        );
                        if !overflow.is_empty() {
                            self.finalize_commit(rt, &overflow);
                        }
                        self.state_changed = true;
                    }
                    return true;
                }
            }
        }

        self.bpmf.clear();
        self.beep = true;
        self.state_changed = true;
        true
    }

    fn resolve_smart_punctuation_key(
        &self,
        rt: &EngineRuntime,
        layout: KeyboardLayout,
        ch: char,
        ctrl: bool,
        alt: bool,
    ) -> Option<String> {
        let candidates = if ctrl && alt {
            vec![format!("_ctrl_opt_{ch}"), format!("_ctrl_opt_{}", ch.to_ascii_lowercase())]
        } else if ctrl {
            vec![format!("_ctrl_{ch}"), format!("_ctrl_{}", ch.to_ascii_lowercase())]
        } else {
            vec![
                format!("_punctuation_{}_{ch}", layout.name()),
                format!("_punctuation_{ch}"),
            ]
        };
        for key in candidates {
            if rt.lexicon.has_unigrams(&key) {
                return Some(key);
            }
        }
        None
    }

    fn handle_traditional_mandarin_key(
        &mut self,
        rt: &mut EngineRuntime,
        key_code: u32,
        ov_modifiers: u32,
    ) -> bool {
        let cfg = rt.traditional_mandarin_config();
        let ctrl = (ov_modifiers & MOD_CTRL) != 0;
        let alt = (ov_modifiers & (MOD_ALT | MOD_OPT)) != 0;
        let shift = (ov_modifiers & MOD_SHIFT) != 0;

        match key_code {
            KEY_BACKSPACE => {
                if !self.bpmf.is_empty() {
                    self.bpmf.backspace();
                    self.state_changed = true;
                    return true;
                }
                return false;
            }
            KEY_ESC => {
                if !self.bpmf.is_empty() {
                    self.bpmf.clear();
                    self.state_changed = true;
                    return true;
                }
                return false;
            }
            KEY_SPACE => {
                if !self.bpmf.is_empty() {
                    return self.finalize_traditional_syllable(rt, &cfg);
                }
                return false;
            }
            KEY_RETURN => {
                if !self.bpmf.is_empty() {
                    self.bpmf.clear();
                    self.state_changed = true;
                    return true;
                }
                return false;
            }
            _ => {}
        }

        if !(33..=126).contains(&key_code) {
            return !self.bpmf.is_empty();
        }
        let ch = key_code as u8 as char;

        if shift || ctrl {
            if let Some(punct_q) = self.resolve_smart_punctuation_key(rt, cfg.layout, ch, ctrl, alt)
            {
                self.bpmf.clear();
                let mut items: Vec<String> = rt
                    .lexicon
                    .find_unigrams(&punct_q)
                    .into_iter()
                    .map(|h| h.value.to_string())
                    .collect();
                if items.is_empty() {
                    items = rt.lexicon.find_bpmf_chars(&punct_q);
                }
                if items.len() == 1 {
                    self.finalize_commit(rt, &items[0]);
                    return true;
                } else if !items.is_empty() {
                    self.candidates = CandidateState::Traditional(items);
                    self.cand_sel_keys = cfg.selection_keys;
                    self.cand_page = 0;
                    self.cand_highlight = 0;
                    self.state_changed = true;
                    return true;
                }
            }
            return !self.bpmf.is_empty();
        }

        if !ctrl && !alt && self.bpmf.is_valid_key(ch) {
            self.bpmf.combine_key(ch);
            if self.bpmf.has_tone_marker() {
                return self.finalize_traditional_syllable(rt, &cfg);
            }
            self.state_changed = true;
            return true;
        }

        // Unshifted layout-specific punctuation when idle
        if !ctrl && !alt && !shift && self.bpmf.is_empty() {
            if let Some(punct_q) = self.resolve_smart_punctuation_key(rt, cfg.layout, ch, false, false)
            {
                let mut items: Vec<String> = rt
                    .lexicon
                    .find_unigrams(&punct_q)
                    .into_iter()
                    .map(|h| h.value.to_string())
                    .collect();
                if items.is_empty() {
                    items = rt.lexicon.find_bpmf_chars(&punct_q);
                }
                if items.len() == 1 {
                    self.finalize_commit(rt, &items[0]);
                    return true;
                } else if !items.is_empty() {
                    self.candidates = CandidateState::Traditional(items);
                    self.cand_sel_keys = cfg.selection_keys;
                    self.cand_page = 0;
                    self.cand_highlight = 0;
                    self.state_changed = true;
                    return true;
                }
            }
        }

        false
    }

    fn finalize_traditional_syllable(
        &mut self,
        rt: &EngineRuntime,
        cfg: &TraditionalMandarinConfig,
    ) -> bool {
        let abs = self.bpmf.absolute_order_query_string();
        let mut items = rt.lexicon.find_bpmf_chars(&abs);
        if items.is_empty() {
            items = rt
                .lexicon
                .find_unigrams(&abs)
                .into_iter()
                .map(|h| h.value.to_string())
                .collect();
        }
        if cfg.use_encoding.eq_ignore_ascii_case("BIG-5") {
            items.retain(|c| win_ffi::is_cp950_encodable(c));
        }
        if items.is_empty() {
            self.bpmf.clear();
            self.beep = true;
            self.state_changed = true;
            return true;
        }
        if items.len() == 1 {
            self.bpmf.clear();
            self.finalize_commit(rt, &items[0]);
            return true;
        }
        self.candidates = CandidateState::Traditional(items);
        self.cand_sel_keys = cfg.selection_keys.clone();
        self.cand_page = 0;
        self.cand_highlight = 0;
        self.state_changed = true;
        true
    }

    fn generic_selection_keys(cin: &CinTable, cfg: &GenericImConfig) -> Vec<char> {
        let mut keys: Vec<char> = if cin.selkey.is_empty() {
            "1234567890".chars().collect()
        } else {
            cin.selkey.chars().collect()
        };
        if cfg.use_space_as_first_candidate {
            if !keys.contains(&' ') {
                keys.insert(0, ' ');
                if keys.len() > 10 {
                    keys.truncate(10);
                }
            }
        } else {
            keys.retain(|c| *c != ' ' && *c != '\t');
            if keys.is_empty() {
                keys = "1234567890".chars().collect();
            }
        }
        keys
    }

    fn compose_generic(
        &mut self,
        rt: &mut EngineRuntime,
        module_id: &str,
        cin: &CinTable,
        cfg: &GenericImConfig,
        send_if_single: bool,
        live_compose: bool,
    ) {
        let pat: String = self.generic_keys.iter().collect();
        if pat.is_empty() {
            self.close_candidates();
            return;
        }
        let limit = if live_compose { 128 } else { 256 };
        let (cands, is_wildcard) = rt.lookup_generic_candidates(module_id, cin, cfg, &pat, limit);
        if cands.is_empty() {
            if send_if_single {
                self.beep = true;
                if cfg.clear_reading_on_error && !cfg.compose_while_typing {
                    self.generic_keys.clear();
                }
            }
            self.close_candidates();
            self.state_changed = true;
            return;
        }
        if cands.len() == 1 && send_if_single {
            self.generic_keys.clear();
            self.close_candidates();
            self.finalize_commit(rt, &cands[0]);
            return;
        }
        let query_key = EngineRuntime::normalize_generic_query_key(module_id, cin, &pat);
        self.candidates = CandidateState::Generic {
            items: cands,
            live_compose,
            module_id: module_id.to_string(),
            query_key,
            is_wildcard,
        };
        self.cand_sel_keys = Self::generic_selection_keys(cin, cfg);
        self.cand_page = 0;
        self.cand_highlight = 0;
        self.state_changed = true;
    }

    /// Maps Chinese-mode full-width punctuation for Generic `.cin` input methods (HK Cangjie 5,
    /// Quick 5, 5-Stroke, and custom `.cin` tables) for keys NOT claimed by radicals or `UseOverrideTable`.
    fn generic_chinese_punctuation(ch: char) -> Option<String> {
        let mapped = match ch {
            ',' => Some("，"),
            '.' => Some("。"),
            '?' => Some("？"),
            '!' => Some("！"),
            ':' => Some("："),
            ';' => Some("；"),
            '(' => Some("（"),
            ')' => Some("）"),
            '[' => Some("「"),
            ']' => Some("」"),
            '{' => Some("『"),
            '}' => Some("』"),
            '<' => Some("《"),
            '>' => Some("》"),
            '\'' | '\\' => Some("、"),
            _ => None,
        };
        mapped.map(|s| s.to_string())
    }

    fn generic_punctuation_for_key(
        rt: &EngineRuntime,
        cfg: &GenericImConfig,
        ch: char,
    ) -> Option<String> {
        if !cfg.use_override_table.is_empty() {
            if let Some(ov) = rt.lookup_cin_table(&cfg.use_override_table) {
                if let Some(first) = ov.lookup_exact(&ch.to_string()).first() {
                    return Some(first.clone());
                }
            }
        }
        Self::generic_chinese_punctuation(ch)
    }

    fn handle_generic_cin_key(
        &mut self,
        rt: &mut EngineRuntime,
        module_id: &str,
        key_code: u32,
        ov_modifiers: u32,
    ) -> bool {
        let cfg = rt.generic_im_config(module_id);
        let ctrl = (ov_modifiers & MOD_CTRL) != 0;
        let alt = (ov_modifiers & (MOD_ALT | MOD_OPT)) != 0;
        let shift = (ov_modifiers & MOD_SHIFT) != 0;

        let Some(cin) = rt.lookup_cin_table(module_id) else {
            return false;
        };

        match key_code {
            KEY_BACKSPACE => {
                if !self.generic_keys.is_empty() {
                    self.generic_keys.pop();
                    self.close_candidates();
                    if cfg.compose_while_typing && !self.generic_keys.is_empty() {
                        self.compose_generic(rt, module_id, &cin, &cfg, false, true);
                    }
                    self.state_changed = true;
                    return true;
                }
                return false;
            }
            KEY_ESC => {
                if !self.generic_keys.is_empty() {
                    self.generic_keys.clear();
                    self.close_candidates();
                    self.state_changed = true;
                    return true;
                }
                return false;
            }
            KEY_SPACE | KEY_RETURN => {
                if self.generic_keys.is_empty() {
                    return false;
                }
                self.compose_generic(rt, module_id, &cin, &cfg, true, false);
                return true;
            }
            _ => {}
        }

        // Ctrl + punctuation shortcuts (`Ctrl + , . ; ' [ ]`) work across all Generic .cin IMs
        // whether idle or immediately after buffered radicals (classic KeyKey muscle memory).
        if ctrl && !alt && (33..=126).contains(&key_code) {
            let ch = key_code as u8 as char;
            if let Some(punct_q) =
                self.resolve_smart_punctuation_key(rt, KeyboardLayout::Standard, ch, true, false)
            {
                if let Some(first_punct) = rt
                    .lexicon
                    .find_unigrams(&punct_q)
                    .first()
                    .map(|h| h.value.to_string())
                {
                    let start_len = self.committed.len();
                    let had_keys = !self.generic_keys.is_empty();
                    if had_keys {
                        let pat: String = self.generic_keys.iter().collect();
                        let (cands, _) =
                            rt.lookup_generic_candidates(module_id, &cin, &cfg, &pat, 4);
                        if let Some(first_cand) = cands.first() {
                            self.generic_keys.clear();
                            self.close_candidates();
                            self.finalize_commit(rt, first_cand);
                            self.close_candidates();
                        } else {
                            self.beep = true;
                            if cfg.clear_reading_on_error && !cfg.compose_while_typing {
                                self.generic_keys.clear();
                            }
                            self.state_changed = true;
                            return true;
                        }
                    }
                    self.finalize_commit(rt, &first_punct);
                    if had_keys && self.committed.len() > start_len {
                        self.last_committed = self.committed[start_len..].to_string();
                    }
                    return true;
                }
            }
            return !self.generic_keys.is_empty();
        }

        if ctrl || alt || !(33..=126).contains(&key_code) {
            return !self.generic_keys.is_empty();
        }
        let ch = key_code as u8 as char;

        // Shift + Alpha commits lowercase English directly in case-insensitive tables (`OVIMGeneric.cpp:382-415`).
        if shift && ch.is_ascii_alphabetic() && !cin.case_sensitive {
            self.generic_keys.clear();
            self.close_candidates();
            self.finalize_commit(rt, &ch.to_ascii_lowercase().to_string());
            return true;
        }

        // Cangjie/Generic `UseOverrideTable` (e.g. `Punctuations-cj-mixedwidth-cin` / `Punctuations-cj-halfwidth-cin`)
        // runs BEFORE radical lookup when the reading buffer is empty.
        if self.generic_keys.is_empty() && !cfg.use_override_table.is_empty() {
            if let Some(ov) = rt.lookup_cin_table(&cfg.use_override_table) {
                let ov_items = ov.lookup_exact(&ch.to_string());
                if ov_items.len() == 1 {
                    self.finalize_commit(rt, &ov_items[0]);
                    return true;
                } else if ov_items.len() > 1 {
                    self.candidates = CandidateState::Generic {
                        items: ov_items,
                        live_compose: false,
                        module_id: cfg.use_override_table.clone(),
                        query_key: ch.to_string(),
                        is_wildcard: false,
                    };
                    self.cand_sel_keys = Self::generic_selection_keys(&ov, &cfg);
                    self.cand_page = 0;
                    self.cand_highlight = 0;
                    self.state_changed = true;
                    return true;
                }
            }
        }

        let allow_key = !shift || !ch.is_ascii_alphabetic() || cin.case_sensitive;
        // Guard legacy `.cin` files (such as Relaxhk.cin) that list unused ASCII digits (`1..6`) in
        // `%keyname`/`%endkey` while zero `%chardef` keys actually use those digits:
        //  - When idle, let unused digits pass straight through to the host application.
        //  - When radicals are buffered without a matching digit extension, treat declared `%endkey`
        //    digits as pure commit/compose triggers without pushing the dead digit into `generic_keys`.
        let is_wc_key = Some(ch) == cfg.match_one_char || Some(ch) == cfg.match_zero_or_more_char;
        let has_buffered_wc = self.generic_keys.iter().any(|&k| {
            Some(k) == cfg.match_one_char || Some(k) == cfg.match_zero_or_more_char
        });
        let norm_digit_ch = if cin.case_sensitive {
            ch
        } else {
            ch.to_ascii_lowercase()
        };
        let mut is_unused_digit_key = false;
        if ch.is_ascii_digit() && !is_wc_key && !has_buffered_wc {
            if self.generic_keys.is_empty() {
                let norm_start = norm_digit_ch.to_string();
                if !cin.has_key_with_prefix(&norm_start) {
                    is_unused_digit_key = true;
                }
            } else {
                let mut norm_probe = String::with_capacity(self.generic_keys.len() + 1);
                for &gk in &self.generic_keys {
                    norm_probe.push(gk);
                }
                norm_probe.push(norm_digit_ch);
                if !cin.has_key_with_prefix(&norm_probe) {
                    if cin.is_end_key(ch) {
                        self.compose_generic(rt, module_id, &cin, &cfg, true, false);
                        return true;
                    }
                    is_unused_digit_key = true;
                }
            }
        }
        // When idle (empty radical buffer), `?` configured as single-char wildcard should commit
        // full-width Chinese `？` unless the table explicitly defines `?` as a `%keyname` radical;
        // once at least one radical is buffered (e.g. `a?`), `?` acts as a wildcard normally.
        let is_idle_punct_wildcard = self.generic_keys.is_empty()
            && Some(ch) == cfg.match_one_char
            && !cin.keynames.contains_key(&ch.to_string())
            && !cin.keynames.contains_key(&ch.to_ascii_lowercase().to_string())
            && Self::generic_chinese_punctuation(ch).is_some();
        if allow_key
            && !is_idle_punct_wildcard
            && !is_unused_digit_key
            && cin.is_valid_key(ch, cfg.match_one_char, cfg.match_zero_or_more_char)
        {
            let is_wc = Some(ch) == cfg.match_one_char || Some(ch) == cfg.match_zero_or_more_char;
            let max_key_cap = if is_wc
                || self.generic_keys.iter().any(|&k| {
                    Some(k) == cfg.match_one_char || Some(k) == cfg.match_zero_or_more_char
                }) {
                cfg.max_radical_length.saturating_add(2)
            } else {
                cfg.max_radical_length
            };
            if self.generic_keys.len() < max_key_cap {
                let stored = if cin.case_sensitive {
                    ch
                } else {
                    ch.to_ascii_lowercase()
                };
                self.generic_keys.push(stored);
                self.state_changed = true;
            } else {
                self.beep = true;
                return true;
            }

            let exclude_end_key = self.generic_keys.len() > 1 && is_wc;
            if (cin.is_end_key(ch) && !exclude_end_key)
                || (cfg.should_commit_at_max_radical_length
                    && self.generic_keys.len() >= cfg.max_radical_length
                    && !exclude_end_key)
            {
                self.compose_generic(rt, module_id, &cin, &cfg, true, false);
                return true;
            }

            if cfg.compose_while_typing {
                self.compose_generic(rt, module_id, &cin, &cfg, false, true);
            }
            return true;
        }

        // Chinese-mode / override-table punctuation fallback (auto-committing buffered radicals first when valid).
        if let Some(punct) = Self::generic_punctuation_for_key(rt, &cfg, ch) {
            if self.generic_keys.is_empty() {
                self.finalize_commit(rt, &punct);
                return true;
            }
            let pat: String = self.generic_keys.iter().collect();
            let (cands, _) = rt.lookup_generic_candidates(module_id, &cin, &cfg, &pat, 4);
            if let Some(first_cand) = cands.first() {
                let start_len = self.committed.len();
                self.generic_keys.clear();
                self.close_candidates();
                self.finalize_commit(rt, first_cand);
                self.close_candidates();
                self.finalize_commit(rt, &punct);
                if self.committed.len() > start_len {
                    self.last_committed = self.committed[start_len..].to_string();
                }
                return true;
            }
            self.beep = true;
            if cfg.clear_reading_on_error && !cfg.compose_while_typing {
                self.generic_keys.clear();
            }
            self.state_changed = true;
            return true;
        }

        if self.generic_keys.is_empty() {
            return false;
        }

        self.beep = true;
        true
    }

    pub fn snapshot(&self, rt: &EngineRuntime, handled: bool) -> StepSnapshot {
        let mut snap = StepSnapshot {
            handled,
            state_changed: self.state_changed || !self.committed.is_empty(),
            beep: self.beep,
            committed_text: self.committed.clone(),
            tool_tip_text: self.tooltip.clone(),
            ..Default::default()
        };

        if self.eval_mode {
            snap.composing_text = format!("={}", self.eval_expr);
            snap.cursor_index_utf16 = snap.composing_text.encode_utf16().count();
            snap.reading_range_utf16 = (0, snap.cursor_index_utf16);
            snap.solid_highlight_ranges
                .push((0, snap.cursor_index_utf16));
        } else if self.one_key_mode && self.smart.is_empty() {
            let trig = if matches!(self.active_one_key_trigger, "" | "ms" | "msctrl") {
                "`"
            } else {
                self.active_one_key_trigger
            };
            snap.composing_text = if matches!(self.active_one_key_trigger, "ms" | "msctrl") {
                format!("`{}", "↓".repeat(self.one_key_input.len()))
            } else { format!("{trig}{}", self.one_key_input) };
            snap.cursor_index_utf16 = snap.composing_text.encode_utf16().count();
            snap.reading_range_utf16 = (0, snap.cursor_index_utf16);
            snap.solid_highlight_ranges
                .push((0, snap.cursor_index_utf16));
        } else if self.active_im == "SmartCantonese" {
            let (text, cursor_u16, highlights) = self.cantonese.build_utf16_view();
            // Highlight trailing raw phonetic prefix (if any) as reading text for InputBufferWindow.
            let trailing_ascii_u16 = text
                .chars()
                .rev()
                .take_while(|c| c.is_ascii_alphabetic() || *c == '\'')
                .count();
            if trailing_ascii_u16 > 0 {
                let total_u16 = text.encode_utf16().count();
                snap.reading_range_utf16 =
                    (total_u16.saturating_sub(trailing_ascii_u16), trailing_ascii_u16);
            }
            snap.composing_text = text;
            snap.cursor_index_utf16 = cursor_u16;
            snap.solid_highlight_ranges = highlights;
        } else if self.active_im == "SmartMandarin" {
            let active_reading = if self.one_key_mode {
                format!("`{}", "↓".repeat(self.one_key_input.len()))
            } else {
                self.bpmf.composed_string()
            };
            let reading_u16 = active_reading.encode_utf16().count();
            let (text, cursor_u16, highlights) = self.smart.build_utf16_view(&active_reading);
            if reading_u16 > 0 {
                snap.reading_range_utf16 =
                    (cursor_u16.saturating_sub(reading_u16), reading_u16);
            }
            snap.composing_text = text;
            snap.cursor_index_utf16 = cursor_u16;
            snap.solid_highlight_ranges = highlights;
        } else if self.active_im == "TraditionalMandarin" {
            snap.composing_text = self.bpmf.composed_string();
            snap.cursor_index_utf16 = snap.composing_text.encode_utf16().count();
            snap.reading_range_utf16 = (0, snap.cursor_index_utf16);
            if snap.cursor_index_utf16 > 0 {
                snap.solid_highlight_ranges
                    .push((0, snap.cursor_index_utf16));
            }
        } else if !self.generic_keys.is_empty() {
            let cfg = rt.generic_im_config(&self.active_im);
            let combined = rt
                .lookup_cin_table(&self.active_im)
                .map(|c| {
                    c.combine_reading(
                        &self.generic_keys,
                        cfg.match_one_char,
                        cfg.match_zero_or_more_char,
                    )
                })
                .unwrap_or_else(|| self.generic_keys.iter().collect());
            snap.composing_text = combined;
            snap.cursor_index_utf16 = snap.composing_text.encode_utf16().count();
            snap.reading_range_utf16 = (0, snap.cursor_index_utf16);
            if snap.cursor_index_utf16 > 0 {
                snap.solid_highlight_ranges
                    .push((0, snap.cursor_index_utf16));
            }
        }

        if self.candidates.is_visible() {
            const DEFAULT_SEL_KEYS: [char; 10] = ['1', '2', '3', '4', '5', '6', '7', '8', '9', '0'];
            let all = self.candidates.all_texts();
            let pp = self.per_page();
            let pc = self.page_count();
            let page = self.cand_page.min(pc.saturating_sub(1));
            let start = page * pp;
            let end = (start + pp).min(all.len());
            snap.candidate_visible = true;
            snap.candidate_horizontal = rt.appearance.horizontal_candidate_panel;
            snap.current_page = page;
            snap.page_count = pc;
            snap.candidates_per_page = pp;
            snap.highlighted_candidate_index = self.cand_highlight.min(end.saturating_sub(start).saturating_sub(1));
            let live_cantonese_unfocused =
                matches!(self.candidates, CandidateState::Cantonese { focused: false, .. });
            let live_generic_unfocused =
                matches!(self.candidates, CandidateState::Generic { live_compose: true, .. });
            snap.candidate_in_control = !live_cantonese_unfocused
                && !live_generic_unfocused
                && !matches!(self.candidates, CandidateState::Associated(_));
            let mask_numeric_tones =
                live_cantonese_unfocused && rt.smart_cantonese_config().allow_numeric_tone_input;
            snap.candidates = all[start..end].to_vec();
            snap.selection_keys = (0..snap.candidates.len())
                .map(|i| {
                    let k = self
                        .cand_sel_keys
                        .get(i)
                        .copied()
                        .unwrap_or(DEFAULT_SEL_KEYS[i % 10]);
                    if live_cantonese_unfocused
                        && (k.is_ascii_alphabetic()
                            || (mask_numeric_tones
                                && k.is_ascii_digit()
                                && self.cantonese.can_accept_tone_digit(k)))
                    {
                        '\u{00B7}'
                    } else {
                        k
                    }
                })
                .collect();
            snap.all_candidates = all;
        }

        snap
    }
}

/// Safe recursive-descent arithmetic evaluator for `Ctrl+9` Evaluator filter.
fn eval_simple_arithmetic(expr: &str) -> Option<f64> {
    struct Parser<'a> {
        b: &'a [u8],
        p: usize,
    }
    impl<'a> Parser<'a> {
        fn skip_ws(&mut self) {
            while self.p < self.b.len() && self.b[self.p].is_ascii_whitespace() {
                self.p += 1;
            }
        }
        fn parse_expr(&mut self) -> Option<f64> {
            let mut lhs = self.parse_term()?;
            loop {
                self.skip_ws();
                if self.p >= self.b.len() {
                    break;
                }
                match self.b[self.p] {
                    b'+' => {
                        self.p += 1;
                        lhs += self.parse_term()?;
                    }
                    b'-' => {
                        self.p += 1;
                        lhs -= self.parse_term()?;
                    }
                    _ => break,
                }
            }
            Some(lhs)
        }
        fn parse_term(&mut self) -> Option<f64> {
            let mut lhs = self.parse_factor()?;
            loop {
                self.skip_ws();
                if self.p >= self.b.len() {
                    break;
                }
                match self.b[self.p] {
                    b'*' => {
                        self.p += 1;
                        lhs *= self.parse_factor()?;
                    }
                    b'/' => {
                        self.p += 1;
                        let rhs = self.parse_factor()?;
                        if rhs.abs() < 1e-12 {
                            return None;
                        }
                        lhs /= rhs;
                    }
                    _ => break,
                }
            }
            Some(lhs)
        }
        fn parse_factor(&mut self) -> Option<f64> {
            self.skip_ws();
            if self.p >= self.b.len() {
                return None;
            }
            if self.b[self.p] == b'-' {
                self.p += 1;
                return Some(-self.parse_factor()?);
            }
            if self.b[self.p] == b'+' {
                self.p += 1;
                return self.parse_factor();
            }
            if self.b[self.p] == b'(' {
                self.p += 1;
                let v = self.parse_expr()?;
                self.skip_ws();
                if self.p < self.b.len() && self.b[self.p] == b')' {
                    self.p += 1;
                    return Some(v);
                }
                return None;
            }
            let start = self.p;
            while self.p < self.b.len()
                && (self.b[self.p].is_ascii_digit() || self.b[self.p] == b'.')
            {
                self.p += 1;
            }
            if self.p == start {
                return None;
            }
            std::str::from_utf8(&self.b[start..self.p])
                .ok()?
                .parse::<f64>()
                .ok()
        }
    }
    if expr.is_empty() {
        return None;
    }
    let mut p = Parser {
        b: expr.as_bytes(),
        p: 0,
    };
    let val = p.parse_expr()?;
    p.skip_ws();
    if p.p == p.b.len() && val.is_finite() {
        Some(val)
    } else {
        None
    }
}

/// Converts an unsigned decimal number string (up to 12 integer digits) into Traditional
/// Chinese financial uppercase (`壹萬貳仟參佰肆拾伍`), Hong Kong Dollar cheque format
/// (`港幣壹萬貳仟參佰肆拾伍圓正`), standard Chinese numerals, and positional digits for the
/// offline `OneKey` command palette.
fn format_chinese_numerals(input: &str) -> Vec<(String, String)> {
    let mut parts = input.splitn(2, '.');
    let int_part = parts.next().unwrap_or("");
    let frac_part = parts.next();
    if int_part.is_empty() || int_part.len() > 12 || !int_part.chars().all(|c| c.is_ascii_digit()) {
        return Vec::new();
    }
    if let Some(f) = frac_part {
        if !f.chars().all(|c| c.is_ascii_digit()) || f.len() > 8 {
            return Vec::new();
        }
    }
    let Ok(val) = int_part.parse::<u64>() else {
        return Vec::new();
    };

    fn group_to_cn(n: u64, digits: &[char; 10], units: &[char; 4], omit_leading_one_ten: bool) -> String {
        let mut out = String::new();
        let d = [
            ((n / 1000) % 10) as usize,
            ((n / 100) % 10) as usize,
            ((n / 10) % 10) as usize,
            (n % 10) as usize,
        ];
        let mut need_zero = false;
        for i in 0..4 {
            if d[i] == 0 {
                if !out.is_empty() {
                    need_zero = true;
                }
            } else {
                if need_zero {
                    out.push(digits[0]);
                    need_zero = false;
                }
                if !(omit_leading_one_ten && i == 2 && d[i] == 1 && out.is_empty()) {
                    out.push(digits[d[i]]);
                }
                if units[i] != '\0' {
                    out.push(units[i]);
                }
            }
        }
        out
    }

    fn int_to_cn(val: u64, financial: bool) -> String {
        let digits: [char; 10] = if financial {
            ['零', '壹', '貳', '參', '肆', '伍', '陸', '柒', '捌', '玖']
        } else {
            ['零', '一', '二', '三', '四', '五', '六', '七', '八', '九']
        };
        let units: [char; 4] = if financial {
            ['仟', '佰', '拾', '\0']
        } else {
            ['千', '百', '十', '\0']
        };
        if val == 0 {
            return digits[0].to_string();
        }
        let sections = [
            (val / 100_000_000, '億'),
            ((val / 10_000) % 10_000, '萬'),
            (val % 10_000, '\0'),
        ];
        let mut out = String::new();
        let mut prev_nonzero = false;
        let mut pending_zero = false;
        for (idx, &(sec, sec_unit)) in sections.iter().enumerate() {
            if sec == 0 {
                if prev_nonzero {
                    pending_zero = true;
                }
                continue;
            }
            if prev_nonzero && (pending_zero || sec < 1000) {
                out.push(digits[0]);
            }
            let omit_one_ten = !financial && !prev_nonzero && idx == 2 && (10..20).contains(&sec);
            out.push_str(&group_to_cn(sec, &digits, &units, omit_one_ten));
            if sec_unit != '\0' {
                out.push(sec_unit);
            }
            prev_nonzero = true;
            pending_zero = false;
        }
        out
    }

    let fin_digits = ['零', '壹', '貳', '參', '肆', '伍', '陸', '柒', '捌', '玖'];
    let std_digits = ['〇', '一', '二', '三', '四', '五', '六', '七', '八', '九'];

    let mut fin = int_to_cn(val, true);
    let mut std_cn = int_to_cn(val, false);
    let mut hkd = format!("港幣{fin}圓");
    if let Some(f) = frac_part.filter(|s| !s.is_empty()) {
        fin.push('點');
        std_cn.push('點');
        for ch in f.chars() {
            let d = (ch as u8 - b'0') as usize;
            fin.push(fin_digits[d]);
            std_cn.push(std_digits[d]);
        }
        let f_bytes: Vec<usize> = f.bytes().map(|b| (b - b'0') as usize).collect();
        if let Some(&jiao) = f_bytes.first() {
            if jiao > 0 {
                hkd.push(fin_digits[jiao]);
                hkd.push('角');
            }
        }
        if let Some(&fen) = f_bytes.get(1) {
            if fen > 0 {
                hkd.push(fin_digits[fen]);
                hkd.push('分');
            }
        }
        if hkd.ends_with('圓') {
            hkd.push('正');
        }
    } else {
        hkd.push('正');
    }

    let mut pos_digits = String::new();
    for ch in input.chars() {
        if ch == '.' {
            pos_digits.push('點');
        } else {
            pos_digits.push(std_digits[(ch as u8 - b'0') as usize]);
        }
    }

    vec![
        (fin.clone(), fin),
        (hkd.clone(), hkd),
        (std_cn.clone(), std_cn),
        (pos_digits.clone(), pos_digits),
    ]
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn test_evaluator_arithmetic() {
        assert_eq!(eval_simple_arithmetic("2+3*4"), Some(14.0));
        assert_eq!(eval_simple_arithmetic("(10-4)/2"), Some(3.0));
        assert_eq!(eval_simple_arithmetic("5/0"), None);
    }

    fn make_test_data_dir(base: &Path) -> PathBuf {
        let data_dir = base.join("data");
        let db_dir = data_dir.join("Databases");
        fs::create_dir_all(&db_dir).unwrap();
        let mut assoc = BTreeMap::new();
        assoc.insert("港".to_string(), "口,幣,島".to_string());
        let klm_bytes = crate::klm::build_klm_bytes(&crate::klm::KlmBuildInput {
            version: "test-1.0".to_string(),
            unigrams: BTreeMap::new(),
            bigrams: Vec::new(),
            bpmf_fwd: BTreeMap::new(),
            bpmf_rev: BTreeMap::new(),
            assoc,
            tc2sc_stage0: BTreeMap::new(),
            tc2sc_stage1: BTreeMap::new(),
            system_cins: Vec::new(),
            canned_messages_xml: String::new(),
        })
        .expect("build minimal klm");
        fs::write(db_dir.join("KeyKeyLexicon.klm"), klm_bytes).unwrap();
        data_dir
    }

    #[test]
    fn test_generic_module_management_and_mru_dynamic_order() {
        let root = std::env::temp_dir().join(format!("kk_generic_unit_{}", std::process::id()));
        let _ = fs::remove_dir_all(&root);
        let data_dir = make_test_data_dir(&root);
        let user_dir = root.join("user");
        let gen_dir = user_dir.join("DataTables").join("Generic");
        fs::create_dir_all(&gen_dir).unwrap();

        let hk_cin = "%gen_inp\n%ename HK\n%cname HK\n%selkey 123456789\n%keyname begin\nh h\nk k\na a\nb b\nc c\nd d\ne e\nf f\n%keyname end\n%chardef begin\nhk 香港\nhk 航空\nhk 許可\nabcdef 長詞測試\nha 哈\nhb 賀\n%chardef end\n";
        fs::write(gen_dir.join("HK.cin"), hk_cin).unwrap();

        // Screenshot 1: suppress all 4 built-in modules, keep only HK enabled, disable Ctrl+\.
        let loader_plist = r#"<?xml version="1.0" encoding="UTF-8"?>
<plist version="1.0">
<dict>
  <key>PrimaryInputMethod</key><string>SmartMandarin</string>
  <key>ToggleInputMethodWithControlBackslash</key><string>false</string>
  <key>ModulesSuppressedFromUI</key>
  <array>
    <string>SmartCantonese</string>
    <string>SmartMandarin</string>
    <string>TraditionalMandarin</string>
    <string>Generic-cj5-hk-cin</string>
    <string>Generic-simplex5-hk-cin</string>
    <string>Generic-cj-cin</string>
    <string>Generic-simplex-cin</string>
    <string>Generic-stroke5-cin</string>
  </array>
</dict>
</plist>
"#;
        fs::write(user_dir.join("com.keykeywin.KeyKey.plist"), loader_plist).unwrap();

        // Screenshot 2: HK settings (Max=20, UseDynamicFrequency=true, ComposeWhileTyping=true, wildcards empty).
        let hk_plist = r#"<?xml version="1.0" encoding="UTF-8"?>
<plist version="1.0">
<dict>
  <key>MaximumRadicalLength</key><string>20</string>
  <key>ShouldCommitAtMaximumRadicalLength</key><string>false</string>
  <key>UseDynamicFrequency</key><string>true</string>
  <key>ClearReadingBufferAtCompositionError</key><string>false</string>
  <key>ComposeWhileTyping</key><string>true</string>
  <key>UseSpaceAsFirstCandidateSelectionKey</key><string>false</string>
  <key>MatchOneChar</key><string></string>
  <key>MatchZeroOrMoreChar</key><string></string>
</dict>
</plist>
"#;
        fs::write(
            user_dir.join("com.keykeywin.KeyKey.Generic-HK-cin.plist"),
            hk_plist,
        )
        .unwrap();

        {
            let mut rt = EngineRuntime::initialize(
                data_dir.clone(),
                user_dir.clone(),
                "zh_TW".to_string(),
            )
            .expect("init rt");
            assert_eq!(rt.primary_input_method(), "Generic-HK-cin");
            assert!(!rt.appearance_settings().toggle_im_with_ctrl_backslash);

            let mut sess = EngineSession::new();
            sess.activate(&mut rt);

            // Auto compose on typing: type 'h' then 'k' -> live candidates in static order [香港, 航空, 許可]
            let s1 = sess.handle_ov_key(&mut rt, b'h' as u32, 0, "");
            assert!(!s1.candidate_visible);
            let s2 = sess.handle_ov_key(&mut rt, b'k' as u32, 0, "");
            assert!(s2.candidate_visible);
            assert_eq!(s2.candidates, vec!["香港", "航空", "許可"]);

            // Pick #3 ('許可') -> must move to front on next typing!
            let s3 = sess.handle_ov_key(&mut rt, b'3' as u32, 0, "");
            assert_eq!(s3.committed_text, "許可");

            sess.handle_ov_key(&mut rt, b'h' as u32, 0, "");
            let s4 = sess.handle_ov_key(&mut rt, b'k' as u32, 0, "");
            assert_eq!(s4.candidates, vec!["許可", "香港", "航空"]);

            // Pick #3 ('航空') -> '航空' becomes #1, '許可' remains #2!
            let s5 = sess.handle_ov_key(&mut rt, b'3' as u32, 0, "");
            assert_eq!(s5.committed_text, "航空");

            sess.handle_ov_key(&mut rt, b'h' as u32, 0, "");
            let s6 = sess.handle_ov_key(&mut rt, b'k' as u32, 0, "");
            assert_eq!(s6.candidates, vec!["航空", "許可", "香港"]);

            // Pick #3 ('香港') -> original #1 returns immediately to #1!
            let s7 = sess.handle_ov_key(&mut rt, b'3' as u32, 0, "");
            assert_eq!(s7.committed_text, "香港");

            // 6-char code works with MaximumRadicalLength=20
            for b in b"abcdef" {
                sess.handle_ov_key(&mut rt, *b as u32, 0, "");
            }
            let long_snap = sess.handle_ov_key(&mut rt, KEY_SPACE, 0, "");
            assert_eq!(long_snap.committed_text, "長詞測試");
            sess.deactivate(&mut rt);
        }

        // Fresh runtime verifies SQLite persistence across restarts: [香港, 航空, 許可]
        {
            let mut rt2 = EngineRuntime::initialize(
                data_dir.clone(),
                user_dir.clone(),
                "zh_TW".to_string(),
            )
            .expect("init rt2");
            let mut sess2 = EngineSession::new();
            sess2.activate(&mut rt2);
            sess2.handle_ov_key(&mut rt2, b'h' as u32, 0, "");
            let snap = sess2.handle_ov_key(&mut rt2, b'k' as u32, 0, "");
            assert_eq!(snap.candidates, vec!["香港", "航空", "許可"]);
            sess2.deactivate(&mut rt2);
        }

        // Test UseSpaceAsFirstCandidateSelectionKey + ShouldCommitAtMaximumRadicalLength + shifted wildcard '?'
        let hk_plist2 = r#"<?xml version="1.0" encoding="UTF-8"?>
<plist version="1.0">
<dict>
  <key>MaximumRadicalLength</key><string>2</string>
  <key>ShouldCommitAtMaximumRadicalLength</key><string>true</string>
  <key>UseDynamicFrequency</key><string>false</string>
  <key>ComposeWhileTyping</key><string>false</string>
  <key>UseSpaceAsFirstCandidateSelectionKey</key><string>true</string>
  <key>MatchOneChar</key><string>?</string>
  <key>MatchZeroOrMoreChar</key><string>*</string>
</dict>
</plist>
"#;
        fs::write(
            user_dir.join("com.keykeywin.KeyKey.Generic-HK-cin.plist"),
            hk_plist2,
        )
        .unwrap();
        {
            let mut rt3 = EngineRuntime::initialize(
                data_dir.clone(),
                user_dir.clone(),
                "zh_TW".to_string(),
            )
            .expect("init rt3");
            let mut sess3 = EngineSession::new();
            sess3.activate(&mut rt3);

            // ShouldCommitAtMaximumRadicalLength=true opens candidates immediately on 2nd char ('k')
            // and UseDynamicFrequency=false restores static .cin order [香港, 航空, 許可]
            sess3.handle_ov_key(&mut rt3, b'h' as u32, 0, "");
            let snap = sess3.handle_ov_key(&mut rt3, b'k' as u32, 0, "");
            assert!(snap.candidate_visible);
            assert_eq!(snap.candidates, vec!["香港", "航空", "許可"]);
            assert_eq!(snap.selection_keys[0], ' ');
            assert_eq!(snap.selection_keys[1], '1');

            // Pressing '1' picks 2nd candidate ('航空') when Space is 1st selection key!
            let pick2 = sess3.handle_ov_key(&mut rt3, b'1' as u32, 0, "");
            assert_eq!(pick2.committed_text, "航空");

            // Shifted wildcard '?' with MOD_SHIFT matches ha/hb/hk
            sess3.handle_ov_key(&mut rt3, b'h' as u32, 0, "");
            let wc = sess3.handle_ov_key(&mut rt3, b'?' as u32, MOD_SHIFT, "");
            assert!(!wc.committed_text.is_empty() || wc.composing_text.contains('?'));
            let wc_cand = sess3.handle_ov_key(&mut rt3, KEY_SPACE, 0, "");
            assert!(wc_cand.candidate_visible && wc_cand.candidates.contains(&"哈".to_string()));
            sess3.handle_ov_key(&mut rt3, KEY_ESC, 0, "");

            // Regression: when AssociatedPhrase is active, a normal commit of "香港" opens the
            // AssociatedPhrase popup for trailing '港' (["口", "幣", "島"]), whereas auto-committing
            // "香港" via a valid radical key ('h') must dismiss that popup before starting the new
            // Generic composition so Esc clears 'h' cleanly.
            rt3.loader_plist
                .root_mut()
                .set_string_array("ActivatedAroundFilters", vec!["AssociatedPhrase".to_string()]);
            // Positive control: Space commits "香港" and opens AssociatedPhrase candidates.
            sess3.handle_ov_key(&mut rt3, b'h' as u32, 0, "");
            let ctrl_panel = sess3.handle_ov_key(&mut rt3, b'k' as u32, 0, "");
            assert!(ctrl_panel.candidate_visible && ctrl_panel.candidates[0] == "香港");
            let ctrl_commit = sess3.handle_ov_key(&mut rt3, KEY_SPACE, 0, "");
            assert_eq!(ctrl_commit.committed_text, "香港");
            assert!(
                ctrl_commit.candidate_visible && ctrl_commit.candidates == vec!["口", "幣", "島"],
                "Positive control: committing 香港 with AssociatedPhrase active must open associated tails"
            );
            let dismiss_assoc = sess3.handle_ov_key(&mut rt3, KEY_ESC, 0, "");
            assert!(!dismiss_assoc.candidate_visible);

            // Non-panel radical auto-commit: pressing 'h' commits "香港" and starts "h" with no leaked popup.
            sess3.handle_ov_key(&mut rt3, b'h' as u32, 0, "");
            let open_panel = sess3.handle_ov_key(&mut rt3, b'k' as u32, 0, "");
            assert!(open_panel.candidate_visible && open_panel.candidates[0] == "香港");
            let auto_commit_next = sess3.handle_ov_key(&mut rt3, b'h' as u32, 0, "");
            assert_eq!(auto_commit_next.committed_text, "香港");
            assert_eq!(auto_commit_next.composing_text, "h");
            assert!(
                !auto_commit_next.candidate_visible,
                "AssociatedPhrase popup must not leak onto newly started Generic composition"
            );
            let esc_clear = sess3.handle_ov_key(&mut rt3, KEY_ESC, 0, "");
            assert!(esc_clear.composing_text.is_empty() && !esc_clear.candidate_visible);
            sess3.deactivate(&mut rt3);
        }

        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn test_phase1_phase2_phase4_workflows() {
        let root = std::env::temp_dir().join(format!("kk_modern_unit_{}", std::process::id()));
        let _ = fs::remove_dir_all(&root);

        let data_dir = root.join("data");
        let db_dir = data_dir.join("Databases");
        fs::create_dir_all(&db_dir).unwrap();

        let q_ni = BopomofoSyllable::from_composed_string("ㄋㄧˇ").absolute_order_string();
        let q_hao = BopomofoSyllable::from_composed_string("ㄏㄠˇ").absolute_order_string();
        let q_deng = BopomofoSyllable::from_composed_string("ㄉㄥˇ").absolute_order_string();
        let q_er = BopomofoSyllable::from_composed_string("ㄦˋ").absolute_order_string();
        let q_nihao = format!("{q_ni}{q_hao}");

        let mut unigrams = BTreeMap::new();
        unigrams.insert(
            q_ni.clone(),
            vec![
                ("你".to_string(), -2.0, -0.3),
                ("擬".to_string(), -2.5, -0.3),
                ("妳".to_string(), -2.6, -0.3),
            ],
        );
        unigrams.insert(
            q_hao.clone(),
            vec![
                ("好".to_string(), -2.0, -0.3),
                ("郝".to_string(), -3.0, -0.3),
                ("號".to_string(), -3.1, -0.3),
                ("豪".to_string(), -3.2, -0.3),
                ("毫".to_string(), -3.3, -0.3),
                ("浩".to_string(), -3.4, -0.3),
                ("耗".to_string(), -3.5, -0.3),
                ("皓".to_string(), -3.6, -0.3),
                ("昊".to_string(), -3.7, -0.3),
                ("鎬".to_string(), -3.8, -0.3),
            ],
        );
        unigrams.insert(
            q_nihao.clone(),
            vec![
                ("你好".to_string(), -1.5, -0.25),
                ("擬好".to_string(), -2.5, -0.25),
            ],
        );

        let mut bpmf_fwd = BTreeMap::new();
        bpmf_fwd.insert(q_ni.clone(), vec!["你".to_string(), "擬".to_string()]);
        bpmf_fwd.insert(q_deng.clone(), vec!["等".to_string()]);
        bpmf_fwd.insert(q_er.clone(), vec!["二".to_string()]);
        let mut bpmf_rev = BTreeMap::new();
        bpmf_rev.insert("日".to_string(), vec![BopomofoSyllable::from_composed_string("ㄖˋ").absolute_order_string()]);

        let cj_cin = CinTable::parse_str(
            "Generic-cj-cin",
            "%gen_inp\n%ename Cangjie\n%keyname begin\na 日\no 人\nn 弓\nf 火\n%keyname end\n%chardef begin\na 日\nonf 你\n%chardef end\n",
        )
        .unwrap();

        let klm_bytes = crate::klm::build_klm_bytes(&crate::klm::KlmBuildInput {
            version: "test-2026".to_string(),
            unigrams,
            bigrams: Vec::new(),
            bpmf_fwd,
            bpmf_rev,
            assoc: BTreeMap::new(),
            tc2sc_stage0: BTreeMap::new(),
            tc2sc_stage1: BTreeMap::new(),
            system_cins: vec![cj_cin],
            canned_messages_xml: String::new(),
        })
        .unwrap();
        fs::write(db_dir.join("KeyKeyLexicon.klm"), klm_bytes).unwrap();

        let user_dir = root.join("user");
        fs::create_dir_all(&user_dir).unwrap();
        let mut rt = EngineRuntime::initialize(data_dir, user_dir.clone(), "zh_TW".to_string())
            .expect("init rt");
        assert_eq!(rt.primary_input_method(), DEFAULT_PRIMARY_INPUT_METHOD);
        assert!(rt.set_primary_input_method("SmartMandarin"));
        let mut sess = EngineSession::new();
        sess.activate(&mut rt);

        // 1. Mid-sentence Shift+Letter & MOD_NUMLOCK passthrough
        for b in b"su3cl3" {
            sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        sess.handle_ov_key(&mut rt, b'M' as u32, MOD_SHIFT, "");
        sess.handle_ov_key(&mut rt, b'2' as u32, MOD_NUMLOCK, "");
        let snap = sess.handle_ov_key(&mut rt, KEY_RETURN, 0, "");
        assert_eq!(snap.committed_text, "你好m2");

        // 2. RepeatLastCommitTextKey (`Ctrl+Alt+G`) repeats "你好m2"
        let rep = sess.handle_ov_key(&mut rt, b'g' as u32, MOD_CTRL | MOD_ALT, "");
        assert_eq!(rep.committed_text, "你好m2");

        // 3. Live Mark-mode tooltip & Ctrl+2 quick phrase save
        for b in b"su3cl3" {
            sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        let mark1 = sess.handle_ov_key(&mut rt, KEY_LEFT, MOD_SHIFT, "");
        assert!(mark1.tool_tip_text.contains("選取範圍"));
        let mark2 = sess.handle_ov_key(&mut rt, KEY_LEFT, MOD_SHIFT, "");
        assert!(mark2.tool_tip_text.contains("正在選取字詞組：「你好」"));
        sess.handle_ov_key(&mut rt, KEY_ESC, 0, ""); // cancel mark
        sess.handle_ov_key(&mut rt, KEY_END, 0, ""); // return cursor to end of buffer
        let quick = sess.handle_ov_key(&mut rt, b'2' as u32, MOD_CTRL, "");
        assert!(quick.tool_tip_text.contains("已新增詞彙：你好"));

        // 4. `<` / `>` candidate paging and inline KEY_DELETE exclusion
        let open = sess.handle_ov_key(&mut rt, KEY_DOWN, 0, "");
        assert!(open.candidate_visible && open.page_count >= 2 && open.current_page == 0);
        let p_next = sess.handle_ov_key(&mut rt, b'>' as u32, MOD_SHIFT, "");
        assert_eq!(p_next.current_page, 1);
        let p_prev = sess.handle_ov_key(&mut rt, b'<' as u32, MOD_SHIFT, "");
        assert_eq!(p_prev.current_page, 0);
        assert_eq!(p_prev.candidates[0], "你好");
        let after_del = sess.handle_ov_key(&mut rt, KEY_DELETE, 0, "");
        assert!(after_del.tool_tip_text.contains("已移除／排斥候選詞：你好"));
        assert!(!after_del.candidates.contains(&"你好".to_string()));
        sess.clear();

        fs::write(
            user_dir.join("com.keykeywin.KeyKey.plist"),
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<plist version=\"1.0\"><dict><key>PrimaryInputMethod</key><string>SmartMandarin</string><key>OneKeyTriggerKey</key><string>ms</string></dict></plist>\n",
        )
        .unwrap();
        rt.check_and_reload_config_if_needed(true, false);
        for (key, expected) in [(',', "，"), ('.', "。"), ('\'', "、"), ('?', "？"), ('`', "`"), ('[', "［")] {
            let start = sess.handle_ov_key(&mut rt, 96, 0, "");
            assert!(start.handled && !start.candidate_visible);
            assert_eq!(sess.handle_ov_key(&mut rt, key as u32, 0, "").committed_text, expected);
        }
        sess.handle_ov_key(&mut rt, 96, 0, "");
        sess.handle_ov_key(&mut rt, KEY_DOWN, 0, "");
        assert_eq!(sess.handle_ov_key(&mut rt, 91, 0, "").committed_text, "「");
        sess.handle_ov_key(&mut rt, 96, 0, "");
        assert!(sess.handle_ov_key(&mut rt, KEY_ESC, 0, "").composing_text.is_empty());
        rt.appearance.one_key_trigger = "msctrl".into();
        assert_eq!(sess.handle_ov_key(&mut rt, 44, MOD_CTRL, "").committed_text, "，");
        for b in b"su3" { sess.handle_ov_key(&mut rt, *b as u32, 0, ""); }
        let prefix = sess.handle_ov_key(&mut rt, 96, 0, "");
        assert_eq!(prefix.composing_text, "你`");
        assert!(prefix.committed_text.is_empty());
        let comma = sess.handle_ov_key(&mut rt, 44, 0, "");
        assert_eq!(comma.composing_text, "你，");
        assert!(comma.committed_text.is_empty());
        for b in b"cl3" { sess.handle_ov_key(&mut rt, *b as u32, 0, ""); }
        assert_eq!(sess.handle_ov_key(&mut rt, KEY_RETURN, 0, "").committed_text, "你，好");
        rt.appearance.one_key_trigger = "ms".into();
        for b in b"cl3cl3" { sess.handle_ov_key(&mut rt, *b as u32, 0, ""); }
        sess.handle_ov_key(&mut rt, KEY_LEFT, 0, "");
        sess.handle_ov_key(&mut rt, 96, 0, "");
        assert_eq!(sess.residue_composing_text(&rt), "好好");
        assert_eq!(sess.handle_ov_key(&mut rt, KEY_ESC, 0, "").composing_text, "好好");
        sess.handle_ov_key(&mut rt, 96, 0, "");
        let mid = sess.handle_ov_key(&mut rt, 44, 0, "");
        assert_eq!(mid.composing_text, "好，好");
        assert_eq!(mid.cursor_index_utf16, 2);
        assert_eq!(sess.handle_ov_key(&mut rt, KEY_BACKSPACE, 0, "").composing_text, "好好");
        sess.handle_ov_key(&mut rt, KEY_RETURN, 0, "");
        for &key in b"su3" {
            sess.handle_ov_key(&mut rt, key as u32, 0, "");
        }
        sess.handle_ov_key(&mut rt, 96, 0, "");
        rt.appearance.one_key_trigger = "`".into();
        let enter = sess.handle_ov_key(&mut rt, KEY_RETURN, 0, "");
        assert!(enter.handled && enter.composing_text.is_empty());
        assert_eq!(enter.committed_text, "\u{4f60}");
        assert!(sess.handle_ov_key(&mut rt, 96, 0, "").candidate_visible);
        rt.appearance.one_key_trigger = "msctrl".into();
        let literal = sess.handle_ov_key(&mut rt, 96, 0, "");
        assert!(!literal.candidate_visible);
        assert_eq!(literal.committed_text, "`");

        // 5. Offline OneKey (opt-in via OneKeyTriggerKey=`): zero ROC/NTD dates/currency, Hong Kong DD/MM/YYYY + 港幣, double-backtick, calculator, Unicode, reverse lookup
        fs::write(
            user_dir.join("com.keykeywin.KeyKey.plist"),
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<plist version=\"1.0\"><dict><key>PrimaryInputMethod</key><string>SmartMandarin</string><key>OneKeyTriggerKey</key><string>`</string></dict></plist>\n",
        )
        .unwrap();
        rt.check_and_reload_config_if_needed(true, false);
        let ok1 = sess.handle_ov_key(&mut rt, b'`' as u32, 0, "");
        assert!(ok1.candidate_visible && ok1.composing_text == "`");
        assert!(
            ok1.all_candidates
                .iter()
                .all(|c| !c.contains("民國") && !c.contains("中華民國")),
            "OneKey root menu must contain zero ROC date entries"
        );
        assert!(
            ok1.all_candidates.iter().any(|c| c.contains("DD/MM/YYYY")),
            "OneKey root menu must offer Hong Kong DD/MM/YYYY date format"
        );
        let dbl = sess.handle_ov_key(&mut rt, b'`' as u32, 0, "");
        assert_eq!(dbl.committed_text, "`");
        assert!(!dbl.candidate_visible);

        sess.handle_ov_key(&mut rt, b'`' as u32, 0, "");
        let d_snap = sess.handle_ov_key(&mut rt, b'd' as u32, 0, "");
        assert!(
            d_snap.candidate_visible
                && d_snap
                    .all_candidates
                    .iter()
                    .all(|c| !c.contains("民國") && !c.contains("中華民國"))
        );
        sess.handle_ov_key(&mut rt, KEY_ESC, 0, "");

        sess.handle_ov_key(&mut rt, b'`' as u32, 0, "");
        let mut num_snap = StepSnapshot::default();
        for b in b"12345" {
            num_snap = sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        assert!(
            num_snap
                .all_candidates
                .iter()
                .any(|c| c == "港幣壹萬貳仟參佰肆拾伍圓正"),
            "OneKey numerals must provide Hong Kong Dollar cheque format"
        );
        assert!(
            num_snap.all_candidates.iter().all(|c| !c.contains("新台幣")),
            "OneKey numerals must not output NTD currency"
        );
        let num_commit = sess.handle_ov_key(&mut rt, KEY_RETURN, 0, "");
        assert_eq!(num_commit.committed_text, "壹萬貳仟參佰肆拾伍");

        sess.handle_ov_key(&mut rt, b'`' as u32, 0, "");
        for b in b"=1250*1.05" {
            sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        let calc_commit = sess.handle_ov_key(&mut rt, KEY_RETURN, 0, "");
        assert_eq!(calc_commit.committed_text, "1312.5");

        sess.handle_ov_key(&mut rt, b'`' as u32, 0, "");
        for b in b"u3007" {
            sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        let uni_commit = sess.handle_ov_key(&mut rt, KEY_RETURN, 0, "");
        assert_eq!(uni_commit.committed_text, "〇");

        // Explicit `u+3007` must reach Unicode hex branch rather than bare arithmetic.
        sess.handle_ov_key(&mut rt, b'`' as u32, 0, "");
        for b in b"u+3007" {
            sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        let uni_plus_commit = sess.handle_ov_key(&mut rt, KEY_RETURN, 0, "");
        assert_eq!(uni_plus_commit.committed_text, "〇");

        // Bare arithmetic still works when strictly arithmetic tokens (`25*4` -> `100`).
        sess.handle_ov_key(&mut rt, b'`' as u32, 0, "");
        for b in b"25*4" {
            sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        let bare_calc = sess.handle_ov_key(&mut rt, KEY_RETURN, 0, "");
        assert_eq!(bare_calc.committed_text, "100");

        sess.handle_ov_key(&mut rt, b'`' as u32, 0, "");
        let mut rev_snap = StepSnapshot::default();
        for b in b"bsu3" {
            rev_snap = sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        assert!(rev_snap.candidate_visible && rev_snap.candidates[0].contains("倉頡:"));
        let rev_commit = sess.handle_ov_key(&mut rt, KEY_RETURN, 0, "");
        assert_eq!(rev_commit.committed_text, "你");

        // Bopomofo reverse lookups containing `/` (ㄥ) or `-` (ㄦ) + digits must not be hijacked by calculator.
        sess.handle_ov_key(&mut rt, b'`' as u32, 0, "");
        for b in b"b2/3" {
            sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        let deng_commit = sess.handle_ov_key(&mut rt, KEY_RETURN, 0, "");
        assert_eq!(deng_commit.committed_text, "等");

        sess.handle_ov_key(&mut rt, b'`' as u32, 0, "");
        for b in b"b-4" {
            sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        let er_commit = sess.handle_ov_key(&mut rt, KEY_RETURN, 0, "");
        assert_eq!(er_commit.committed_text, "二");

        // 6. UserCannedMessages.plist live hot-reload into symbol_categories
        let user_canned_xml = r#"<?xml version="1.0" encoding="UTF-8"?>
<plist version="1.0">
<dict>
  <key>CannedMessages</key>
  <array>
    <dict>
      <key>Name</key><string>我的罐頭</string>
      <key>IsSymbolButtonList</key><string>false</string>
      <key>Messages</key>
      <array>
        <string>test@example.com</string>
      </array>
    </dict>
  </array>
</dict>
</plist>
"#;
        fs::write(user_dir.join("UserCannedMessages.plist"), user_canned_xml).unwrap();
        assert!(rt.check_and_reload_config_if_needed(true, false));
        assert!(rt
            .symbol_categories()
            .iter()
            .any(|c| c.name == "我的罐頭" && c.items.contains(&"test@example.com".to_string())));

        sess.deactivate(&mut rt);
        drop(sess);
        drop(rt);
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn test_hong_kong_cantonese_cin_workflow() {
        let root = std::env::temp_dir().join(format!(
            "kk_hk_cantonese_cin_{}",
            std::process::id()
        ));
        let _ = fs::remove_dir_all(&root);
        let data_dir = make_test_data_dir(&root);
        let user_dir = root.join("user");
        let gen_dir = user_dir.join("DataTables").join("Generic");
        fs::create_dir_all(&gen_dir).unwrap();

        // Cantonese .cin with multi-char phrases, HKSCS Plane-2 SIP char 𨋢 (U+282E2), and no explicit plist!
        let cantonese_cin = "\
%gen_inp
%ename Cantonese
%tcname 廣東話
%selkey 123456789
%keyname begin
m m
g g
o o
i i
h h
e e
l l
p p
%keyname end
%chardef begin
m 唔
m 味
mg 五
mgoi 唔該
mgoi 唔該晒
heoi 去
heoi 墟
lip 𨋢
%chardef end
";
        fs::write(gen_dir.join("Cantonese.cin"), cantonese_cin).unwrap();

        // Case-sensitive custom .cin using %keep_key_case directive (no -casesensitive filename needed).
        let keep_case_cin = "\
%gen_inp
%ename KeepCaseHK
%tcname 大小寫表
%keep_key_case
%selkey 123456789
%keyname begin
a a
A A
%keyname end
%chardef begin
a 細階
A 大階
%chardef end
";
        fs::write(gen_dir.join("KeepCaseHK.cin"), keep_case_cin).unwrap();

        let mut rt = EngineRuntime::initialize(
            data_dir.clone(),
            user_dir.clone(),
            "zh_HK".to_string(),
        )
        .expect("init zh_HK rt");
        assert!(rt.set_primary_input_method("Generic-Cantonese-cin"));

        let mut sess = EngineSession::new();
        sess.activate(&mut rt);

        // 1. Default UseDynamicFrequency=true on newly imported custom .cin without explicit plist!
        for b in b"heoi" {
            sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        let c1 = sess.handle_ov_key(&mut rt, KEY_SPACE, 0, "");
        assert!(c1.candidate_visible && c1.candidates == vec!["去", "墟"]);

        // Single-press Backspace inside open non-live Generic candidate panel pops last key ('i' -> "heo")!
        let bs = sess.handle_ov_key(&mut rt, KEY_BACKSPACE, 0, "");
        assert!(!bs.candidate_visible && bs.composing_text == "heo");
        sess.handle_ov_key(&mut rt, b'i' as u32, 0, "");
        let c2 = sess.handle_ov_key(&mut rt, KEY_SPACE, 0, "");
        assert!(c2.candidate_visible && c2.candidates == vec!["去", "墟"]);

        // Pick #2 ("墟") -> default MRU puts "墟" in front on next typing!
        let pick = sess.handle_ov_key(&mut rt, b'2' as u32, 0, "");
        assert_eq!(pick.committed_text, "墟");
        for b in b"heoi" {
            sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        let c3 = sess.handle_ov_key(&mut rt, KEY_SPACE, 0, "");
        assert_eq!(c3.candidates, vec!["墟", "去"]);

        // Shift+Letter inside open case-insensitive Generic candidate panel commits lowercase English cleanly!
        let shift_eng = sess.handle_ov_key(&mut rt, b'A' as u32, MOD_SHIFT, "");
        assert_eq!(shift_eng.committed_text, "a");
        assert!(!shift_eng.candidate_visible && shift_eng.composing_text.is_empty());

        // 2. HKSCS Plane-2 SIP character (𨋢 U+282E2) commit + opt-in OneKey `u282E2` + `cmg*` wildcard search
        for b in b"lip" {
            sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        let lift = sess.handle_ov_key(&mut rt, KEY_SPACE, 0, "");
        assert_eq!(lift.committed_text, "𨋢");

        fs::write(
            user_dir.join("com.keykeywin.KeyKey.plist"),
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<plist version=\"1.0\"><dict><key>PrimaryInputMethod</key><string>Generic-Cantonese-cin</string><key>OneKeyTriggerKey</key><string>`</string></dict></plist>\n",
        )
        .unwrap();
        rt.check_and_reload_config_if_needed(true, false);
        sess.handle_ov_key(&mut rt, b'`' as u32, 0, "");
        for b in b"u282E2" {
            sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        let u_lift = sess.handle_ov_key(&mut rt, KEY_RETURN, 0, "");
        assert_eq!(u_lift.committed_text, "𨋢");

        sess.handle_ov_key(&mut rt, b'`' as u32, 0, "");
        let mut wc_snap = StepSnapshot::default();
        for b in b"cmg*" {
            wc_snap = sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        assert!(
            wc_snap.candidate_visible
                && wc_snap.all_candidates.iter().any(|c| c.starts_with("唔該") && c.contains("廣東話:mgoi")),
            "OneKey `cmg*` must match Cantonese .cin wildcard entries with custom .cin code label"
        );
        sess.handle_ov_key(&mut rt, KEY_ESC, 0, "");

        // 3. Multi-character Cantonese phrase reverse lookup + case-sensitive OneKey `cA`
        assert!(rt.set_reverse_lookup("ReverseLookup-Generic-Cantonese-cin"));
        assert!(rt.set_primary_input_method("Generic-KeepCaseHK-cin"));
        sess.handle_ov_key(&mut rt, b'A' as u32, MOD_SHIFT, "");
        let kc_upper = sess.handle_ov_key(&mut rt, KEY_SPACE, 0, "");
        assert_eq!(kc_upper.committed_text, "大階");

        sess.handle_ov_key(&mut rt, b'`' as u32, 0, "");
        let mut kc_onekey = StepSnapshot::default();
        for b in b"cA" {
            kc_onekey = sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        assert!(
            kc_onekey.candidate_visible && kc_onekey.candidates[0].starts_with("大階"),
            "OneKey `cA` must preserve uppercase for %keep_key_case custom .cin"
        );
        sess.handle_ov_key(&mut rt, KEY_ESC, 0, "");

        let rev_phrase = rt.compute_reverse_lookup_tooltip("唔該", "Generic-KeepCaseHK-cin");
        assert!(
            rev_phrase.contains("廣東話反查 唔該: mgoi"),
            "ReverseLookup must match whole multi-char Cantonese .cin phrases: got {rev_phrase}"
        );
        let rev_hkscs = rt.compute_reverse_lookup_tooltip("𨋢", "Generic-KeepCaseHK-cin");
        assert!(
            rev_hkscs.contains("廣東話反查 𨋢: lip"),
            "ReverseLookup must match HKSCS Plane-2 SIP chars: got {rev_hkscs}"
        );

        // 4a. Alphabetic `%selkey asdfghjkl` in a case-insensitive Cantonese .cin:
        //     Shift+A must pass through as lowercase "a" rather than selecting 'a' (#1),
        //     while unshifted 's' still selects candidate #2.
        let alpha_sel_cin = "\
%gen_inp
%ename CantoneseAlphaSel
%tcname 廣東話字母選字
%selkey asdfghjkl
%keyname begin
h h
e e
o o
i i
%keyname end
%chardef begin
heoi 去
heoi 墟
%chardef end
";
        fs::write(gen_dir.join("CantoneseAlphaSel.cin"), alpha_sel_cin).unwrap();

        // 4b. Alphabetic `%selkey a123` in a `%keep_key_case` .cin with ComposeWhileTyping=true:
        //     Shift+A must compose uppercase radical 'A' ("aA" -> "大小混合") instead of folding
        //     onto lowercase selkey 'a', while unshifted 'a' still selects candidate #1.
        let keep_case_sel_cin = "\
%gen_inp
%ename KeepCaseSel
%tcname 大小寫選字
%keep_key_case
%selkey a123
%keyname begin
a a
A A
%keyname end
%chardef begin
a 細階
a 細二
aA 大小混合
%chardef end
";
        fs::write(gen_dir.join("KeepCaseSel.cin"), keep_case_sel_cin).unwrap();
        let keep_case_sel_plist = r#"<?xml version="1.0" encoding="UTF-8"?>
<plist version="1.0">
<dict>
  <key>ComposeWhileTyping</key>
  <string>true</string>
</dict>
</plist>
"#;
        fs::write(
            user_dir.join(format!("{LOADER_IDENTIFIER}.Generic-KeepCaseSel-cin.plist")),
            keep_case_sel_plist,
        )
        .unwrap();
        assert!(rt.check_and_reload_config_if_needed(true, false));

        assert!(rt.set_primary_input_method("Generic-CantoneseAlphaSel-cin"));
        for b in b"heoi" {
            sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        let alpha_open = sess.handle_ov_key(&mut rt, KEY_SPACE, 0, "");
        assert!(alpha_open.candidate_visible && alpha_open.candidates == vec!["去", "墟"]);
        let alpha_shift_a = sess.handle_ov_key(&mut rt, b'A' as u32, MOD_SHIFT, "");
        assert_eq!(
            alpha_shift_a.committed_text, "a",
            "Shift+A with %selkey asdfghjkl must pass through as lowercase English 'a'"
        );
        assert!(!alpha_shift_a.candidate_visible && alpha_shift_a.composing_text.is_empty());

        for b in b"heoi" {
            sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        let alpha_open2 = sess.handle_ov_key(&mut rt, KEY_SPACE, 0, "");
        assert!(alpha_open2.candidate_visible && alpha_open2.candidates == vec!["去", "墟"]);
        let alpha_pick_s = sess.handle_ov_key(&mut rt, b's' as u32, 0, "");
        assert_eq!(
            alpha_pick_s.committed_text, "墟",
            "Unshifted 's' with %selkey asdfghjkl must select candidate #2"
        );

        assert!(rt.set_primary_input_method("Generic-KeepCaseSel-cin"));
        let kcs_live = sess.handle_ov_key(&mut rt, b'a' as u32, 0, "");
        assert!(kcs_live.candidate_visible && kcs_live.candidates == vec!["細階", "細二"]);
        let kcs_shift_a = sess.handle_ov_key(&mut rt, b'A' as u32, MOD_SHIFT, "");
        assert!(
            kcs_shift_a.committed_text.is_empty() && kcs_shift_a.composing_text == "aA",
            "Shift+A in %keep_key_case with %selkey a123 must compose radical 'A', not select 'a': got {:?}",
            kcs_shift_a
        );
        let kcs_commit = sess.handle_ov_key(&mut rt, KEY_SPACE, 0, "");
        assert_eq!(kcs_commit.committed_text, "大小混合");

        let kcs_live2 = sess.handle_ov_key(&mut rt, b'a' as u32, 0, "");
        assert!(kcs_live2.candidate_visible && kcs_live2.candidates == vec!["細階", "細二"]);
        let kcs_sel_lower_a = sess.handle_ov_key(&mut rt, b'a' as u32, 0, "");
        assert_eq!(
            kcs_sel_lower_a.committed_text, "細階",
            "Unshifted 'a' in %keep_key_case with %selkey a123 must still select candidate #1"
        );

        sess.deactivate(&mut rt);
        drop(sess);
        drop(rt);
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn test_smart_cantonese_yale_jyutping_and_hk_suite() {
        let root = std::env::temp_dir().join(format!(
            "kk_canto_hk_suite_{}",
            std::process::id()
        ));
        let _ = fs::remove_dir_all(&root);
        let data_dir = root.join("data");
        let db_dir = data_dir.join("Databases");
        fs::create_dir_all(&db_dir).unwrap();

        let mut unigrams = BTreeMap::new();
        unigrams.insert("@C:ngo".to_string(), vec![("我".to_string(), -2.1, -0.3)]);
        unigrams.insert("@C:hai".to_string(), vec![("係".to_string(), -2.2, -0.3)]);
        unigrams.insert("@C:nei".to_string(), vec![("你".to_string(), -2.2, -0.3)]);
        unigrams.insert("@C:hoeng".to_string(), vec![("香".to_string(), -2.6, -0.3)]);
        unigrams.insert("@C:gong".to_string(), vec![("港".to_string(), -2.6, -0.3)]);
        unigrams.insert("@C:jan".to_string(), vec![("人".to_string(), -2.4, -0.3)]);
        unigrams.insert("@C:m".to_string(), vec![("唔".to_string(), -2.2, -0.3)]);
        unigrams.insert("@C:goi".to_string(), vec![("該".to_string(), -2.8, -0.3)]);
        unigrams.insert("@C:saai".to_string(), vec![("晒".to_string(), -2.8, -0.3)]);
        unigrams.insert(
            "@C:jat".to_string(),
            vec![("一".to_string(), -2.1, -0.3), ("日".to_string(), -2.6, -0.3)],
        );
        unigrams.insert("@CT:jat1".to_string(), vec![("一".to_string(), -2.1, -0.3)]);
        unigrams.insert("@CT:jat6".to_string(), vec![("日".to_string(), -2.6, -0.3)]);
        unigrams.insert("@C:ngo-hai".to_string(), vec![("我係".to_string(), -1.9, -0.25)]);
        unigrams.insert("@C:hoeng-gong".to_string(), vec![("香港".to_string(), -1.8, -0.25)]);
        unigrams.insert(
            "@C:hoeng-gong-jan".to_string(),
            vec![("香港人".to_string(), -1.7, -0.25)],
        );
        unigrams.insert(
            "@C:m-goi-saai".to_string(),
            vec![("唔該晒".to_string(), -1.7, -0.25)],
        );
        unigrams.insert("@CA:mgs".to_string(), vec![("唔該晒".to_string(), -1.8, -0.25)]);
        unigrams.insert("@CA:zhj".to_string(), vec![("張學友".to_string(), -1.9, -0.25)]);
        unigrams.insert("@CR:日".to_string(), vec![("jat6".to_string(), 0.0, 0.0)]);
        unigrams.insert("@CR:一".to_string(), vec![("jat1".to_string(), 0.0, 0.0)]);
        unigrams.insert("@CR:香".to_string(), vec![("hoeng1".to_string(), 0.0, 0.0)]);
        unigrams.insert("@CR:港".to_string(), vec![("gong2".to_string(), 0.0, 0.0)]);
        unigrams.insert("@CR:人".to_string(), vec![("jan4".to_string(), 0.0, 0.0)]);
        unigrams.insert("@CR:我".to_string(), vec![("ngo5".to_string(), 0.0, 0.0)]);
        unigrams.insert("@CR:係".to_string(), vec![("hai6".to_string(), 0.0, 0.0)]);

        let relaxhk_cin = CinTable::parse_str(
            "Generic-Relaxhk-cin",
            "%gen_inp\n%ename RelaxHK\n%cname 鬆馳粵拼\n%tcname 鬆馳粵拼\n%scname 松驰粤拼\n%selkey 1234567890\n%endkey 123456\n%keyname begin\nn n\ng g\no o\n1 1\n2 2\n%keyname end\n%chardef begin\nngo 我\nngo 傲\n%chardef end\n",
        )
        .unwrap();
        let cj5_cin = CinTable::parse_str(
            "Generic-cj5-hk-cin",
            "%gen_inp\n%ename Cangjie5HK\n%tcname 倉頡五代（香港）\n%selkey 123456789\n%keyname begin\nh 竹\nd 木\na 日\n%keyname end\n%chardef begin\nhda 香\na 日\n%chardef end\n",
        )
        .unwrap();
        let q5_cin = CinTable::parse_str(
            "Generic-simplex5-hk-cin",
            "%gen_inp\n%ename Quick5HK\n%tcname 速成五代（香港）\n%selkey 123456789\n%keyname begin\nh 竹\na 日\n%keyname end\n%chardef begin\nha 白\nha 香\n%chardef end\n",
        )
        .unwrap();
        let cj_cin = CinTable::parse_str(
            "Generic-cj-cin",
            "%gen_inp\n%ename Cangjie\n%tcname 倉頡\n%selkey 123456789\n%keyname begin\na 日\n%keyname end\n%chardef begin\na 日\n%chardef end\n",
        )
        .unwrap();
        let sx_cin = CinTable::parse_str(
            "Generic-simplex-cin",
            "%gen_inp\n%ename Simplex\n%tcname 簡易\n%selkey 123456789\n%keyname begin\na 日\n%keyname end\n%chardef begin\na 日\n%chardef end\n",
        )
        .unwrap();
        let st5_cin = CinTable::parse_str(
            "Generic-stroke5-cin",
            "%gen_inp\n%ename Stroke5\n%tcname 五筆畫\n%selkey 123456789\n%keyname begin\nh 一\nw 一\ns 丨\np 丿\na 丿\nn 丶\nd 丶\nz 乛\n%keyname end\n%chardef begin\nh 一\npn 人\npn 入\npn 八\npnh 今\npns 介\npnp 從\npnn 父\npnz 分\npnhh 全\npnhs 金\npnhp 企\npnhn 令\npnhz 合\nszhh 日\n%chardef end\n",
        )
        .unwrap();

        let klm_bytes = crate::klm::build_klm_bytes(&crate::klm::KlmBuildInput {
            version: "test-hk-2026".to_string(),
            unigrams,
            bigrams: Vec::new(),
            bpmf_fwd: BTreeMap::new(),
            bpmf_rev: BTreeMap::new(),
            assoc: BTreeMap::new(),
            tc2sc_stage0: BTreeMap::new(),
            tc2sc_stage1: BTreeMap::new(),
            system_cins: vec![relaxhk_cin, cj5_cin, q5_cin, cj_cin, sx_cin, st5_cin],
            canned_messages_xml: String::new(),
        })
        .unwrap();
        fs::write(db_dir.join("KeyKeyLexicon.klm"), klm_bytes).unwrap();

        let user_dir = root.join("user");
        fs::create_dir_all(&user_dir).unwrap();
        let mut rt = EngineRuntime::initialize(data_dir, user_dir.clone(), "zh_HK".to_string())
            .expect("init zh_HK rt");
        assert_eq!(rt.available_input_methods().len(), 9);
        assert_eq!(rt.available_input_methods()[1].identifier, "Generic-Relaxhk-cin");
        assert_eq!(rt.available_input_methods()[1].localized_name, "鬆馳粵拼");

        // 1. SmartCantonese (default Yale): continuous sentence + low-h + default-OFF fuzzy/abbrev + opt-in + OneKey `y`
        assert!(rt.set_primary_input_method("SmartCantonese"));
        let mut sess = EngineSession::new();
        sess.activate(&mut rt);

        for b in b"ngohaiheunggongyan" {
            sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        let sent = sess.handle_ov_key(&mut rt, KEY_RETURN, 0, "");
        assert_eq!(sent.committed_text, "我係香港人");

        // Yale low-register `-h`: `yaht` -> `日`
        for b in b"yaht" {
            sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        let yaht = sess.handle_ov_key(&mut rt, KEY_RETURN, 0, "");
        assert_eq!(yaht.committed_text, "日");

        // By default (v1.0.6), EnableInitialAbbreviations & FuzzyLazySounds are OFF, so `jhy` must NOT match `張學友`.
        for b in b"jhy" {
            sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        let ab_default = sess.handle_ov_key(&mut rt, KEY_RETURN, 0, "");
        assert_ne!(
            ab_default.committed_text, "張學友",
            "EnableInitialAbbreviations must default to false"
        );

        // Opting in via SmartCantonese plist re-enables Yale initial abbreviation `jhy` -> `張學友`.
        fs::write(
            user_dir.join("com.keykeywin.KeyKey.SmartCantonese.plist"),
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<plist version=\"1.0\"><dict><key>FuzzyLazySounds</key><string>true</string><key>EnableInitialAbbreviations</key><string>true</string></dict></plist>\n",
        )
        .unwrap();
        rt.check_and_reload_config_if_needed(true, false);
        for b in b"jhy" {
            sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        let ab = sess.handle_ov_key(&mut rt, KEY_RETURN, 0, "");
        assert_eq!(ab.committed_text, "張學友");

        // Opt-in OneKey `yheunggong` offline Cantonese lookup
        fs::write(
            user_dir.join("com.keykeywin.KeyKey.plist"),
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<plist version=\"1.0\"><dict><key>PrimaryInputMethod</key><string>SmartCantonese</string><key>OneKeyTriggerKey</key><string>`</string></dict></plist>\n",
        )
        .unwrap();
        rt.check_and_reload_config_if_needed(true, false);
        sess.handle_ov_key(&mut rt, b'`' as u32, 0, "");
        let mut ok_y = StepSnapshot::default();
        for b in b"yheunggong" {
            ok_y = sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        assert!(ok_y.candidate_visible && ok_y.candidates[0].starts_with("香港"));
        let ok_commit = sess.handle_ov_key(&mut rt, KEY_RETURN, 0, "");
        assert_eq!(ok_commit.committed_text, "香港");

        // 2. Quick 5 HK (`Generic-simplex5-hk-cin`) default MRU + ReverseLookup-Cantonese-Yale
        assert!(rt.set_reverse_lookup("ReverseLookup-Cantonese-Yale"));
        assert!(rt.set_primary_input_method("Generic-simplex5-hk-cin"));
        sess.handle_ov_key(&mut rt, b'h' as u32, 0, "");
        let q5_open = sess.handle_ov_key(&mut rt, b'a' as u32, 0, "");
        assert_eq!(q5_open.candidates, vec!["白", "香"]);
        let q5_pick = sess.handle_ov_key(&mut rt, b'2' as u32, 0, "");
        assert_eq!(q5_pick.committed_text, "香");
        assert!(
            q5_pick.tool_tip_text.contains("耶魯反查 香") && q5_pick.tool_tip_text.contains("heung1"),
            "got tooltip: {}",
            q5_pick.tool_tip_text
        );
        // Next typing of `ha` must promote `香` to #1 via default MRU!
        sess.handle_ov_key(&mut rt, b'h' as u32, 0, "");
        let q5_mru = sess.handle_ov_key(&mut rt, b'a' as u32, 0, "");
        assert_eq!(q5_mru.candidates, vec!["香", "白"]);
        sess.handle_ov_key(&mut rt, KEY_ESC, 0, "");

        // 3. 5-Stroke (`Generic-stroke5-cin`) dual keymaps: `pn` (hspnz) and `ad` (wsadz) both produce `人`!
        assert!(rt.set_primary_input_method("Generic-stroke5-cin"));
        sess.handle_ov_key(&mut rt, b'p' as u32, 0, "");
        sess.handle_ov_key(&mut rt, b'n' as u32, 0, "");
        let st_hspnz = sess.handle_ov_key(&mut rt, KEY_SPACE, 0, "");
        assert_eq!(st_hspnz.committed_text, "人");

        sess.handle_ov_key(&mut rt, b'a' as u32, 0, "");
        sess.handle_ov_key(&mut rt, b'd' as u32, 0, "");
        let st_wsadz = sess.handle_ov_key(&mut rt, KEY_SPACE, 0, "");
        assert_eq!(st_wsadz.committed_text, "人");

        // 4. Multi-page live custom `.cin` with `UseSpaceAsFirstCandidateSelectionKey=false` must
        //    keep Space paging (only `Generic-stroke5-cin` commits highlighted on Space while live).
        let gen_dir = user_dir.join("DataTables").join("Generic");
        fs::create_dir_all(&gen_dir).unwrap();
        let live_cin = "%gen_inp\n%ename LiveCustom\n%tcname 自訂分頁\n%selkey 123456789\n%keyname begin\na a\n%keyname end\n%chardef begin\na 一\na 二\na 三\na 四\na 五\na 六\na 七\na 八\na 九\na 十\na 十一\na 十二\n%chardef end\n";
        fs::write(gen_dir.join("LiveCustom.cin"), live_cin).unwrap();
        let live_plist = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<plist version=\"1.0\"><dict>\n  <key>ComposeWhileTyping</key><string>true</string>\n  <key>UseSpaceAsFirstCandidateSelectionKey</key><string>false</string>\n</dict></plist>\n";
        fs::write(
            user_dir.join("com.keykeywin.KeyKey.Generic-LiveCustom-cin.plist"),
            live_plist,
        )
        .unwrap();
        rt.check_and_reload_config_if_needed(true, false);
        assert!(rt.set_primary_input_method("Generic-LiveCustom-cin"));
        let lc_open = sess.handle_ov_key(&mut rt, b'a' as u32, 0, "");
        assert!(lc_open.candidate_visible && lc_open.current_page == 0 && lc_open.page_count == 2);
        let lc_page2 = sess.handle_ov_key(&mut rt, KEY_SPACE, 0, "");
        assert!(
            lc_page2.committed_text.is_empty()
                && lc_page2.candidate_visible
                && lc_page2.current_page == 1,
            "Live custom .cin must keep Space paging when Space selection is disabled"
        );
        sess.handle_ov_key(&mut rt, KEY_ESC, 0, "");
        sess.deactivate(&mut rt);

        // 5. Legacy pre-suite KLM lacking HK `.cin` tables must NOT advertise unbacked tables.
        let legacy_data = make_test_data_dir(&root.join("legacy"));
        let legacy_user = root.join("legacy_user");
        fs::create_dir_all(&legacy_user).unwrap();
        let mut legacy_rt =
            EngineRuntime::initialize(legacy_data, legacy_user, "zh_HK".to_string())
                .expect("init legacy rt");
        assert!(
            !legacy_rt
                .available_input_methods()
                .iter()
                .any(|m| m.identifier == "Generic-stroke5-cin"),
            "Unbacked Stroke5 must not be advertised against pre-suite KLM"
        );
        assert!(!legacy_rt.set_primary_input_method("Generic-stroke5-cin"));
        drop(legacy_rt);
        drop(sess);
        drop(rt);

        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn test_chinese_converter_toggle_key_disabled_and_default() {
        let root = std::env::temp_dir().join(format!(
            "keykey_rust_simp_key_{}_{}",
            std::process::id(),
            std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .unwrap()
                .as_nanos()
        ));
        let data_dir = make_test_data_dir(&root);
        let user_dir = root.join("user");
        fs::create_dir_all(&user_dir).unwrap();

        let mut rt = EngineRuntime::initialize(data_dir, user_dir.clone(), "zh_HK".to_string())
            .expect("init rt");
        assert!(!rt.appearance_settings().show_notify_window);
        assert_eq!(rt.appearance_settings().chinese_converter_toggle_key, "s");
        assert_eq!(rt.appearance_settings().one_key_trigger, "", "OneKey must be disabled by default");

        // Verify One-Key Space lock (when explicitly opted in) and Ctrl+9 entry stay quiet (zero unsolicited tutorial tooltips).
        let mut sess = EngineSession::new();
        sess.activate(&mut rt);
        let eval_open = sess.handle_ov_key(&mut rt, b'9' as u32, MOD_CTRL, "");
        assert!(eval_open.handled && eval_open.tool_tip_text.is_empty());
        sess.handle_ov_key(&mut rt, KEY_ESC, 0, "");
        let plist_path = user_dir.join("com.keykeywin.KeyKey.plist");
        fs::write(
            &plist_path,
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<plist version=\"1.0\"><dict><key>OneKeyTriggerKey</key><string>`</string></dict></plist>\n",
        )
        .unwrap();
        rt.check_and_reload_config_if_needed(true, false);
        let one_key = sess.handle_ov_key(&mut rt, b'`' as u32, 0, "");
        assert!(one_key.handled && one_key.candidate_visible && one_key.tool_tip_text.is_empty());
        let one_key_lock = sess.handle_ov_key(&mut rt, KEY_SPACE, 0, "");
        assert!(one_key_lock.handled && one_key_lock.tool_tip_text.is_empty());
        sess.handle_ov_key(&mut rt, KEY_ESC, 0, "");

        fs::write(
            &plist_path,
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<plist version=\"1.0\"><dict><key>ChineseConverterToggleKey</key><string></string></dict></plist>\n",
        )
        .unwrap();
        rt.check_and_reload_config_if_needed(true, false);
        assert_eq!(rt.appearance_settings().chinese_converter_toggle_key, "");

        fs::write(
            &plist_path,
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<plist version=\"1.0\"><dict><key>ChineseConverterToggleKey</key><string>None</string></dict></plist>\n",
        )
        .unwrap();
        rt.check_and_reload_config_if_needed(true, false);
        assert_eq!(rt.appearance_settings().chinese_converter_toggle_key, "");

        fs::write(
            &plist_path,
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<plist version=\"1.0\"><dict><key>ChineseConverterToggleKey</key><string>K</string></dict></plist>\n",
        )
        .unwrap();
        rt.check_and_reload_config_if_needed(true, false);
        assert_eq!(rt.appearance_settings().chinese_converter_toggle_key, "k");
        drop(sess);
        drop(rt);

        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn test_soul_fidelity_cantonese_generic_assoc_and_onekey() {
        let root = std::env::temp_dir().join(format!(
            "kk_soul_fidelity_{}_{}",
            std::process::id(),
            std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .unwrap()
                .as_nanos()
        ));
        let _ = fs::remove_dir_all(&root);
        let data_dir = root.join("data");
        let db_dir = data_dir.join("Databases");
        fs::create_dir_all(&db_dir).unwrap();

        let cj5_cin = CinTable::parse_str(
            "Generic-cj5-hk-cin",
            "%gen_inp\n%ename Cangjie 5 (HK)\n%tcname 倉頡五代（香港）\n%selkey 123456789\n%keyname begin\na 日\nb 月\n%keyname end\n%chardef begin\na 日\na 曰\nab 明\n%chardef end\n",
        )
        .unwrap();
        let mut assoc = BTreeMap::new();
        assoc.insert(
            "港".to_string(),
            "島,鐵,幣,口,人,大,府,股,元,督,商,澳".to_string(),
        );
        let klm_bytes = crate::klm::build_klm_bytes(&crate::klm::KlmBuildInput {
            version: "2.1.0-soul".to_string(),
            unigrams: BTreeMap::from([
                ("@C:hoeng-gong".to_string(), vec![("香港".to_string(), -2.0, 0.0)]),
                ("@C:hoeng".to_string(), vec![("香".to_string(), -2.5, 0.0), ("鄉".to_string(), -3.0, 0.0)]),
                ("@C:gong".to_string(), vec![("港".to_string(), -2.5, 0.0), ("講".to_string(), -3.0, 0.0)]),
                ("@CR:香".to_string(), vec![("hoeng1".to_string(), 0.0, 0.0)]),
                ("@CR:港".to_string(), vec![("gong2".to_string(), 0.0, 0.0)]),
                ("_ctrl_,".to_string(), vec![("，".to_string(), 0.0, 0.0)]),
            ]),
            bigrams: Vec::new(),
            bpmf_fwd: BTreeMap::new(),
            bpmf_rev: BTreeMap::new(),
            assoc,
            tc2sc_stage0: BTreeMap::new(),
            tc2sc_stage1: BTreeMap::new(),
            system_cins: vec![cj5_cin],
            canned_messages_xml: String::new(),
        })
        .unwrap();
        fs::write(db_dir.join("KeyKeyLexicon.klm"), klm_bytes).unwrap();

        let user_dir = root.join("user");
        fs::create_dir_all(&user_dir).unwrap();
        // Enable AssociatedPhrase + ReverseLookup-Cantonese-Yale
        fs::write(
            user_dir.join("com.keykeywin.KeyKey.plist"),
            r#"<?xml version="1.0" encoding="UTF-8"?>
<plist version="1.0"><dict>
  <key>PrimaryInputMethod</key><string>SmartCantonese</string>
  <key>UiLanguage</key><string>en</string>
  <key>OneKeyTriggerKey</key><string>`</string>
  <key>ActivatedAroundFilters</key><array>
    <string>AssociatedPhrase</string>
    <string>ReverseLookup-Cantonese-Yale</string>
  </array>
</dict></plist>"#,
        )
        .unwrap();

        let mut rt = EngineRuntime::initialize(data_dir, user_dir.clone(), "zh_HK".to_string())
            .expect("init rt");
        // 1. UiLanguage synced runtime locale -> en symbol category name
        assert_eq!(rt.symbol_categories()[0].name, "Common Punctuation");

        let mut sess = EngineSession::new();
        sess.activate(&mut rt);

        // 2. SmartCantonese Shift+Letter uppercase default = true
        let up = sess.handle_ov_key(&mut rt, b'H' as u32, MOD_SHIFT, "");
        assert_eq!(up.committed_text, "H");

        // 3. SmartCantonese Shift+Enter commits raw ASCII (both direct AND with candidate panel open)
        for b in b"heunggong" {
            sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        let raw_ascii = sess.handle_ov_key(&mut rt, KEY_RETURN, MOD_SHIFT, "");
        assert_eq!(raw_ascii.committed_text, "heunggong");

        for b in b"heunggong" {
            sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        let opened_canto = sess.handle_ov_key(&mut rt, KEY_DOWN, 0, "");
        assert!(opened_canto.candidate_visible);
        let raw_ascii_from_panel = sess.handle_ov_key(&mut rt, KEY_RETURN, MOD_SHIFT, "");
        assert_eq!(raw_ascii_from_panel.committed_text, "heunggong");
        assert!(!raw_ascii_from_panel.candidate_visible);

        // Reverse lookup does not join characters across ASCII gaps ("香ABC港" must not label "香港")
        let gap_tip = rt.compute_reverse_lookup_tooltip("香ABC港", "Generic-cj5-hk-cin");
        assert!(!gap_tip.contains("香港"));

        // 4. SmartCantonese cursor-back Space opens candidates + `<`/`>` -> `《`/`》`
        for b in b"heunggong" {
            sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        sess.handle_ov_key(&mut rt, KEY_LEFT, 0, "");
        let open_cand = sess.handle_ov_key(&mut rt, KEY_SPACE, 0, "");
        assert!(open_cand.candidate_visible, "Space with cursor before end must open candidate panel");
        sess.handle_ov_key(&mut rt, KEY_ESC, 0, "");
        sess.handle_ov_key(&mut rt, KEY_END, 0, "");
        let book_open = sess.handle_ov_key(&mut rt, b'<' as u32, MOD_SHIFT, "");
        assert_eq!(book_open.composing_text, "香港《");
        let book_close = sess.handle_ov_key(&mut rt, b'>' as u32, MOD_SHIFT, "");
        assert_eq!(book_close.composing_text, "香港《》");
        let commit_cn = sess.handle_ov_key(&mut rt, KEY_RETURN, 0, "");
        assert_eq!(commit_cn.committed_text, "香港《》");

        // 5. Associated Phrases publish `!@#$%^&*(` keys and support PageDown paging
        for b in b"heunggong" {
            sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        let after_commit = sess.handle_ov_key(&mut rt, KEY_RETURN, 0, "");
        assert_eq!(after_commit.committed_text, "香港");
        assert!(after_commit.candidate_visible, "Associated Phrases panel should appear after committing 香港");
        assert_eq!(after_commit.selection_keys[0], '!');
        assert!(after_commit.page_count >= 2);
        let paged = sess.handle_ov_key(&mut rt, KEY_PAGE_DOWN, 0, "");
        assert!(paged.candidate_visible && paged.current_page == 1, "PageDown must advance Associated Phrases page");
        sess.handle_ov_key(&mut rt, KEY_ESC, 0, "");

        // 6. One-Key root uses `·` bullets, Down locks with `1..`, Space commits root highlight
        let ok_root = sess.handle_ov_key(&mut rt, b'`' as u32, 0, "");
        assert!(ok_root.candidate_visible && ok_root.selection_keys[0] == '·');
        let ok_lock = sess.handle_ov_key(&mut rt, KEY_DOWN, 0, "");
        assert!(ok_lock.candidate_visible && ok_lock.selection_keys[0] == '1');
        sess.handle_ov_key(&mut rt, KEY_ESC, 0, "");
        sess.handle_ov_key(&mut rt, b'`' as u32, 0, "");
        let ok_space = sess.handle_ov_key(&mut rt, KEY_SPACE, 0, "");
        assert!(ok_space.handled && !ok_space.candidate_visible, "Space at One-Key root commits highlighted item");

        // 7. Generic Chinese-mode full-width punctuation & open-panel punctuation auto-commit
        assert!(rt.set_primary_input_method("Generic-cj5-hk-cin"));
        sess.deactivate(&mut rt);
        sess.activate(&mut rt);
        let qmark = sess.handle_ov_key(&mut rt, b'?' as u32, MOD_SHIFT, "");
        assert_eq!(qmark.committed_text, "？");
        // Once a radical is buffered, `?` still serves as wildcard (`a?` -> `明`)
        sess.handle_ov_key(&mut rt, b'a' as u32, 0, "");
        sess.handle_ov_key(&mut rt, b'?' as u32, MOD_SHIFT, "");
        let wc_commit = sess.handle_ov_key(&mut rt, KEY_SPACE, 0, "");
        assert_eq!(wc_commit.committed_text, "明");
        // Type 'a' -> Space opens 2-candidate panel [日, 曰] -> pressing ',' auto-commits 日＋，
        sess.handle_ov_key(&mut rt, b'a' as u32, 0, "");
        let panel = sess.handle_ov_key(&mut rt, KEY_SPACE, 0, "");
        assert!(panel.candidate_visible);
        let auto_commit = sess.handle_ov_key(&mut rt, b',' as u32, 0, "");
        assert_eq!(auto_commit.committed_text, "日，");
        assert!(!auto_commit.candidate_visible);
        let rep = sess.repeat_last_commit(&mut rt);
        assert_eq!(rep.committed_text, "日，", "Repeat Last Commit must repeat candidate + punctuation together");

        // Removing UiLanguage restores original startup_locale ("zh_HK")
        fs::write(
            user_dir.join("com.keykeywin.KeyKey.plist"),
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<plist version=\"1.0\"><dict><key>PrimaryInputMethod</key><string>Generic-cj5-hk-cin</string></dict></plist>\n",
        )
        .unwrap();
        rt.check_and_reload_config_if_needed(true, false);
        assert_eq!(rt.locale(), "zh_HK");
        assert_eq!(rt.symbol_categories()[0].name, "常用標點");

        // Open Generic candidate panel + Ctrl+, routes through candidate panel preserving highlight
        sess.handle_ov_key(&mut rt, b'a' as u32, 0, "");
        let panel2 = sess.handle_ov_key(&mut rt, KEY_SPACE, 0, "");
        assert!(panel2.candidate_visible);
        sess.handle_ov_key(&mut rt, KEY_DOWN, 0, "");
        let ctrl_panel_commit = sess.handle_ov_key(&mut rt, b',' as u32, MOD_CTRL, "");
        assert_eq!(ctrl_panel_commit.committed_text, "曰，");
        assert!(!ctrl_panel_commit.candidate_visible);

        // Unmatched buffered radical + Ctrl+, preserves radicals when ClearReadingBufferAtCompositionError=false
        fs::write(
            user_dir.join("com.keykeywin.KeyKey.Generic-cj5-hk-cin.plist"),
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<plist version=\"1.0\"><dict><key>ClearReadingBufferAtCompositionError</key><string>false</string></dict></plist>\n",
        )
        .unwrap();
        rt.check_and_reload_config_if_needed(true, false);
        sess.handle_ov_key(&mut rt, b'b' as u32, 0, "");
        sess.handle_ov_key(&mut rt, b'b' as u32, 0, "");
        let unmatched_ctrl = sess.handle_ov_key(&mut rt, b',' as u32, MOD_CTRL, "");
        assert!(unmatched_ctrl.beep && unmatched_ctrl.committed_text.is_empty());
        assert!(!unmatched_ctrl.composing_text.is_empty());
        sess.handle_ov_key(&mut rt, KEY_ESC, 0, "");

        // 8. Generic residue_composing_text returns empty (so CapsLock mid-radical discards cleanly)
        sess.handle_ov_key(&mut rt, b'a' as u32, 0, "");
        assert!(sess.residue_composing_text(&rt).is_empty());
        sess.handle_ov_key(&mut rt, KEY_ESC, 0, "");

        // 9. Tier 1 UiLocale (`zh-CN` hyphen vs `zh_CN` underscore & `en`), Shift+Enter edge cases,
        //    and Cantonese punctuation candidate Delete guard.
        fs::write(
            user_dir.join("com.keykeywin.KeyKey.plist"),
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<plist version=\"1.0\"><dict><key>PrimaryInputMethod</key><string>SmartCantonese</string><key>UiLanguage</key><string>zh-CN</string><key>OneKeyTriggerKey</key><string>`</string></dict></plist>\n",
        )
        .unwrap();
        rt.check_and_reload_config_if_needed(true, false);
        let ims_cn = rt.available_input_methods();
        assert_eq!(
            ims_cn.iter().find(|m| m.identifier == "SmartCantonese").map(|m| m.localized_name.as_str()),
            Some("智慧粤语")
        );
        assert_eq!(
            ims_cn.iter().find(|m| m.identifier == "TraditionalMandarin").map(|m| m.localized_name.as_str()),
            Some("传统注音")
        );
        sess.deactivate(&mut rt);
        sess.activate(&mut rt);
        let ok_cn = sess.handle_ov_key(&mut rt, b'`' as u32, 0, "");
        assert!(ok_cn.candidates.iter().any(|c| c.contains("当前时间")));
        assert!(ok_cn.candidates.iter().any(|c| c.contains("全角左单引号")));
        sess.handle_ov_key(&mut rt, KEY_ESC, 0, "");

        // English locale One-Key & Cantonese action tooltips
        fs::write(
            user_dir.join("com.keykeywin.KeyKey.plist"),
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<plist version=\"1.0\"><dict><key>PrimaryInputMethod</key><string>SmartCantonese</string><key>UiLanguage</key><string>en</string></dict></plist>\n",
        )
        .unwrap();
        fs::write(
            user_dir.join("com.keykeywin.KeyKey.SmartCantonese.plist"),
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<plist version=\"1.0\"><dict><key>ShiftKeyAlwaysCommitUppercaseCharacters</key><string>false</string></dict></plist>\n",
        )
        .unwrap();
        rt.check_and_reload_config_if_needed(true, false);
        sess.deactivate(&mut rt);
        sess.activate(&mut rt);
        // Shift+Letter preserves uppercase in raw_ascii_text even when ShiftKeyAlwaysCommitUppercaseCharacters=false
        for b in b"heung" {
            sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        sess.handle_ov_key(&mut rt, b'H' as u32, MOD_SHIFT, "");
        sess.handle_ov_key(&mut rt, b'k' as u32, 0, "");
        let raw_shift_enter = sess.handle_ov_key(&mut rt, KEY_RETURN, MOD_SHIFT, "");
        assert_eq!(raw_shift_enter.committed_text, "heungHk");

        // Shift+Enter while marking a phrase commits raw ASCII instead of saving phrase
        for b in b"heunggong" {
            sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        let mark_step = sess.handle_ov_key(&mut rt, KEY_LEFT, MOD_SHIFT, "");
        assert!(mark_step.tool_tip_text.contains("Selection") || mark_step.tool_tip_text.contains("Selected"));
        let mark_shift_enter = sess.handle_ov_key(&mut rt, KEY_RETURN, MOD_SHIFT, "");
        assert_eq!(mark_shift_enter.committed_text, "heunggong");

        // Delete on Cantonese punctuation candidate beeps with zero false exclusion tooltip
        for b in b"heunggong" {
            sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        sess.handle_ov_key(&mut rt, b',' as u32, 0, "");
        let p_open = sess.handle_ov_key(&mut rt, KEY_DOWN, 0, "");
        assert!(p_open.candidate_visible);
        let p_del = sess.handle_ov_key(&mut rt, KEY_DELETE, 0, "");
        assert!(p_del.beep && p_del.tool_tip_text.is_empty(), "Punctuation Delete must beep silently without false exclusion toast");
        sess.handle_ov_key(&mut rt, KEY_ESC, 0, "");
        sess.handle_ov_key(&mut rt, KEY_ESC, 0, "");
        drop(sess);
        drop(rt);

        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn test_unsignaled_cross_process_module_plist_hot_reload() {
        let root = std::env::temp_dir().join(format!(
            "kk_unsignaled_reload_{}_{}",
            std::process::id(),
            std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .unwrap()
                .as_nanos()
        ));
        let _ = fs::remove_dir_all(&root);
        let data_dir = root.join("data");
        let db_dir = data_dir.join("Databases");
        fs::create_dir_all(&db_dir).unwrap();

        let klm_bytes = crate::klm::build_klm_bytes(&crate::klm::KlmBuildInput {
            version: "2.1.0-reload".to_string(),
            unigrams: BTreeMap::from([
                ("@C:hoeng".to_string(), vec![("香".to_string(), -2.0, 0.0)]),
                ("@C:gong".to_string(), vec![("港".to_string(), -2.0, 0.0)]),
                ("@C:hoeng-gong".to_string(), vec![("香港".to_string(), -1.5, 0.0)]),
                ("@CR:香".to_string(), vec![("hoeng1".to_string(), 0.0, 0.0)]),
                ("@CR:港".to_string(), vec![("gong2".to_string(), 0.0, 0.0)]),
            ]),
            bigrams: Vec::new(),
            bpmf_fwd: BTreeMap::new(),
            bpmf_rev: BTreeMap::new(),
            tc2sc_stage0: BTreeMap::new(),
            tc2sc_stage1: BTreeMap::new(),
            system_cins: Vec::new(),
            assoc: BTreeMap::new(),
            canned_messages_xml: String::new(),
        })
        .unwrap();
        fs::write(db_dir.join("KeyKeyLexicon.klm"), &klm_bytes).unwrap();

        let user_dir = root.join("user");
        fs::create_dir_all(&user_dir).unwrap();
        let canto_plist = user_dir.join("com.keykeywin.KeyKey.SmartCantonese.plist");
        fs::write(
            &canto_plist,
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<plist version=\"1.0\"><dict><key>RomanizationScheme</key><string>Yale</string></dict></plist>\n",
        )
        .unwrap();

        let mut rt = EngineRuntime::initialize(data_dir, user_dir, "zh-HK".to_string()).expect("runtime ok");
        let mut sess = EngineSession::new();
        sess.activate(&mut rt);

        // Verify initial Yale works (`heunggong` -> 香港)
        for b in b"heunggong" {
            sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        let yale_commit = sess.handle_ov_key(&mut rt, KEY_RETURN, 0, "");
        assert_eq!(yale_commit.committed_text, "香港");

        // Switch away to SmartMandarin so SmartCantonese is a loaded NON-active module_plist,
        // then simulate Preferences saving SmartCantonese=Jyutping while Process A consumed the named event.
        assert!(rt.set_primary_input_method("SmartMandarin"));
        fs::write(
            &canto_plist,
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<plist version=\"1.0\"><dict><key>RomanizationScheme</key><string>Jyutping</string></dict></plist>\n",
        )
        .unwrap();
        rt.last_reload_check_tick = 0;
        let changed = rt.check_and_reload_config_if_needed(false, false);
        assert!(
            changed,
            "Unsignaled idle poll must detect modified loaded module_plist even when another module is active"
        );
        assert_eq!(
            rt.module_plist_root("SmartCantonese")
                .and_then(|r| r.get_str("RomanizationScheme")),
            Some("Jyutping")
        );
        drop(sess);
        drop(rt);

        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn test_live_cantonese_progressive_selection_frequency_and_tone_letters() {
        let root = std::env::temp_dir().join(format!(
            "kk_canto_live_freq_{}_{}",
            std::process::id(),
            std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .unwrap()
                .as_nanos()
        ));
        let _ = fs::remove_dir_all(&root);
        let data_dir = root.join("data");
        let db_dir = data_dir.join("Databases");
        fs::create_dir_all(&db_dir).unwrap();

        let klm_bytes = crate::klm::build_klm_bytes(&crate::klm::KlmBuildInput {
            version: "2.1.0-live-canto".to_string(),
            unigrams: BTreeMap::from([
                (
                    "@C:sik".to_string(),
                    vec![
                        ("食".to_string(), -2.0, 0.0),
                        ("色".to_string(), -2.5, 0.0),
                        ("識".to_string(), -3.0, 0.0),
                        ("惜".to_string(), -3.5, 0.0),
                        ("息".to_string(), -4.0, 0.0),
                        ("釋".to_string(), -4.5, 0.0),
                        ("式".to_string(), -5.0, 0.0),
                        ("飾".to_string(), -5.5, 0.0),
                        ("適".to_string(), -6.0, 0.0),
                        ("錫".to_string(), -6.5, 0.0),
                        ("淅".to_string(), -7.0, 0.0),
                    ],
                ),
                (
                    "@CT:sik1".to_string(),
                    vec![
                        ("色".to_string(), -2.5, 0.0),
                        ("識".to_string(), -3.0, 0.0),
                        ("惜".to_string(), -3.5, 0.0),
                    ],
                ),
                (
                    "@CT:sik6".to_string(),
                    vec![("食".to_string(), -2.0, 0.0)],
                ),
                (
                    "@C:faan".to_string(),
                    vec![
                        ("飯".to_string(), -2.0, 0.0),
                        ("返".to_string(), -2.5, 0.0),
                        ("番".to_string(), -3.0, 0.0),
                    ],
                ),
                (
                    "@C:sik-faan".to_string(),
                    vec![("食飯".to_string(), -1.5, 0.0)],
                ),
                (
                    "@C:hoeng".to_string(),
                    vec![("香".to_string(), -2.0, 0.0)],
                ),
                (
                    "@C:gong".to_string(),
                    vec![("港".to_string(), -2.0, 0.0)],
                ),
                (
                    "@C:hoeng-gong".to_string(),
                    vec![("香港".to_string(), -1.5, 0.0)],
                ),
                (
                    "@C:jat".to_string(),
                    vec![("一".to_string(), -2.0, 0.0), ("日".to_string(), -2.5, 0.0)],
                ),
                (
                    "@CT:jat1".to_string(),
                    vec![("一".to_string(), -2.0, 0.0)],
                ),
                (
                    "@CT:jat6".to_string(),
                    vec![("日".to_string(), -2.5, 0.0)],
                ),
                ("@CR:食".to_string(), vec![("sik6".to_string(), 0.0, 0.0)]),
                ("@CR:色".to_string(), vec![("sik1".to_string(), 0.0, 0.0)]),
                ("@CR:識".to_string(), vec![("sik1".to_string(), 0.0, 0.0)]),
                ("@CR:一".to_string(), vec![("jat1".to_string(), 0.0, 0.0)]),
                ("@CR:日".to_string(), vec![("jat6".to_string(), 0.0, 0.0)]),
            ]),
            bigrams: Vec::new(),
            bpmf_fwd: BTreeMap::new(),
            bpmf_rev: BTreeMap::new(),
            tc2sc_stage0: BTreeMap::new(),
            tc2sc_stage1: BTreeMap::new(),
            system_cins: Vec::new(),
            assoc: BTreeMap::new(),
            canned_messages_xml: String::new(),
        })
        .unwrap();
        fs::write(db_dir.join("KeyKeyLexicon.klm"), &klm_bytes).unwrap();

        let user_dir = root.join("user");
        fs::create_dir_all(&user_dir).unwrap();

        let mut rt = EngineRuntime::initialize(data_dir.clone(), user_dir.clone(), "zh_HK".to_string())
            .expect("init rt");
        // Verify floating bar appearance defaults
        assert!(rt.appearance_settings().show_floating_bar);
        assert!(!rt.appearance_settings().floating_bar_mini_mode);
        assert_eq!(rt.appearance_settings().floating_bar_pos_x, -1);
        assert_eq!(rt.appearance_settings().floating_bar_pos_y, -1);

        let mut sess = EngineSession::new();
        sess.activate(&mut rt);

        // 1. Live zero-flicker candidate window on EVERY keystroke including incomplete prefix "h" & "heun"
        let s_h = sess.handle_ov_key(&mut rt, b'h' as u32, 0, "");
        assert!(s_h.candidate_visible && !s_h.candidates.is_empty(), "Incomplete prefix 'h' must show live completions");
        // Selecting an incomplete prefix completion (`h` -> `香`) must commit `香` (NOT raw `'h'`)!
        let h_commit = sess.handle_ov_key(&mut rt, b'1' as u32, 0, "");
        assert_eq!(h_commit.committed_text, "香", "Selecting incomplete prefix completion must commit the Chinese candidate");
        assert!(!h_commit.candidate_visible);

        sess.handle_ov_key(&mut rt, b'h' as u32, 0, "");
        for b in b"eun" {
            let step = sess.handle_ov_key(&mut rt, *b as u32, 0, "");
            assert!(step.candidate_visible && !step.candidates.is_empty(), "Mid-syllable typing must never flicker empty");
        }
        // cancel_candidates() dismisses candidate panel WITHOUT clearing preedit
        let cc = sess.cancel_candidates(&mut rt);
        assert!(!cc.candidate_visible && cc.composing_text == "heun", "cancel_candidates() must keep preedit intact");
        // Single-press Esc clears live typing immediately
        let esc1 = sess.handle_ov_key(&mut rt, KEY_ESC, 0, "");
        assert!(esc1.composing_text.is_empty() && !esc1.candidate_visible, "Single-press Esc must clear live Cantonese composition");

        // Numpad digit with MOD_NUMLOCK must insert literal digit instead of picking candidate
        for b in b"sik" {
            sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        let np1 = sess.handle_ov_key(&mut rt, b'1' as u32, MOD_NUMLOCK, "");
        assert!(np1.committed_text.is_empty() && np1.composing_text.ends_with('1'), "Numpad 1 must insert literal '1', got {:?}", np1.composing_text);
        sess.handle_ov_key(&mut rt, KEY_ESC, 0, "");

        // 2. Single-press Backspace edits directly during live typing
        for b in b"sik" {
            sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        let bs = sess.handle_ov_key(&mut rt, KEY_BACKSPACE, 0, "");
        assert_eq!(bs.composing_text, "si");
        sess.handle_ov_key(&mut rt, KEY_ESC, 0, "");

        // 3. Multi-page `sik` (11 items -> 2 pages under default 10-key `1234567890`), `-`/`=` paging, and direct `0` selection
        let mut s_sik = StepSnapshot::default();
        for b in b"sik" {
            s_sik = sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        assert!(
            s_sik.candidate_visible
                && s_sik.page_count == 2
                && s_sik.candidates.len() == 10
                && s_sik.selection_keys[9] == '0'
                && s_sik.candidates[0] == "食"
                && s_sik.candidates[9] == "錫"
        );
        let p2 = sess.handle_ov_key(&mut rt, b'=' as u32, 0, "");
        assert!(p2.candidate_visible && p2.current_page == 1 && p2.candidates[0] == "淅");
        let p1 = sess.handle_ov_key(&mut rt, b'-' as u32, 0, "");
        assert!(p1.candidate_visible && p1.current_page == 0 && p1.candidates[0] == "食");
        // Direct `'0'` selects the 10th candidate ("錫") immediately!
        let pick0 = sess.handle_ov_key(&mut rt, b'0' as u32, 0, "");
        assert_eq!(pick0.committed_text, "錫");
        assert!(!pick0.candidate_visible);

        // 4. Multi-word usage-frequency ranking persisted to SQLite WAL:
        //    Pick 識 3x, 惜 2x, 色 1x -> order must become [識, 惜, 色, 食, ...] across restart!
        let pick_word = |sess: &mut EngineSession, rt: &mut EngineRuntime, target: &str| {
            let mut snap = StepSnapshot::default();
            for b in b"sik" {
                snap = sess.handle_ov_key(rt, *b as u32, 0, "");
            }
            let pos = snap
                .candidates
                .iter()
                .position(|c| c == target)
                .unwrap_or_else(|| panic!("expected {target} in {:?}", snap.candidates));
            let digit = (b'1' + pos as u8) as u32;
            let commit = sess.handle_ov_key(rt, digit, 0, "");
            assert_eq!(commit.committed_text, target);
            assert!(!commit.candidate_visible);
        };
        for _ in 0..3 {
            pick_word(&mut sess, &mut rt, "識");
        }
        for _ in 0..2 {
            pick_word(&mut sess, &mut rt, "惜");
        }
        pick_word(&mut sess, &mut rt, "色");

        // Fresh EngineRuntime & EngineSession from disk (verifies immediate WAL persistence without deactivate)
        drop(sess);
        drop(rt);
        let mut rt2 = EngineRuntime::initialize(data_dir.clone(), user_dir.clone(), "zh_HK".to_string())
            .expect("re-init rt2");
        let mut sess2 = EngineSession::new();
        sess2.activate(&mut rt2);
        let mut s_freq = StepSnapshot::default();
        for b in b"sik" {
            s_freq = sess2.handle_ov_key(&mut rt2, *b as u32, 0, "");
        }
        assert_eq!(
            &s_freq.candidates[..5],
            &["識", "惜", "色", "錫", "食"],
            "True usage-frequency ranking must persist across restarts (3x 識 > 2x 惜 > 1x newer 色 > 1x older 錫 > static 食)"
        );
        // Default Space behavior (`UseSpaceAsFirstCandidateSelectionKey = false`):
        // Space advances to next candidate page (0 -> 1 -> 0); Esc hides panel, Space re-opens it; Enter commits #1 (`識`).
        let space_p2 = sess2.handle_ov_key(&mut rt2, KEY_SPACE, 0, "");
        assert!(
            space_p2.candidate_visible && space_p2.current_page == 1 && space_p2.committed_text.is_empty(),
            "Default SmartCantonese Space must flip to page 2 without committing, got {:?}",
            space_p2
        );
        let space_p1 = sess2.handle_ov_key(&mut rt2, KEY_SPACE, 0, "");
        assert!(
            space_p1.candidate_visible && space_p1.current_page == 0 && space_p1.candidates[0] == "識",
            "Second Space must wrap back to page 1 with 識 highlighted"
        );
        let esc_hide = sess2.handle_ov_key(&mut rt2, KEY_ESC, 0, "");
        assert!(!esc_hide.candidate_visible && !esc_hide.composing_text.is_empty());
        let space_reopen = sess2.handle_ov_key(&mut rt2, KEY_SPACE, 0, "");
        assert!(
            space_reopen.candidate_visible && space_reopen.committed_text.is_empty(),
            "Space after Esc in next-page mode must re-open candidate panel instead of committing"
        );
        let enter_commit = sess2.handle_ov_key(&mut rt2, KEY_RETURN, 0, "");
        assert_eq!(enter_commit.committed_text, "識");

        // 5. Progressive left-to-right multi-syllable selection (`sikfaan` -> `識` -> `番` -> auto-commit `識番`)
        let mut s_sf = StepSnapshot::default();
        for b in b"sikfaan" {
            s_sf = sess2.handle_ov_key(&mut rt2, *b as u32, 0, "");
        }
        assert_eq!(s_sf.candidates[0], "食飯", "Full phrase must lead sikfaan candidates");
        assert_eq!(s_sf.candidates[1], "識", "Most-used single char 識 must follow 食飯");
        let after_first = sess2.handle_ov_key(&mut rt2, b'2' as u32, 0, "");
        assert!(after_first.committed_text.is_empty(), "Partial pin must not auto-commit yet");
        assert!(after_first.candidate_visible, "Live candidates must immediately advance to unpinned `faan`");
        assert!(after_first.candidates.contains(&"番".to_string()));
        let faan_pos = after_first.candidates.iter().position(|c| c == "番").unwrap();
        let after_second = sess2.handle_ov_key(&mut rt2, (b'1' + faan_pos as u8) as u32, 0, "");
        assert_eq!(after_second.committed_text, "識番", "Pinning final syllable must auto-commit 識番");
        assert!(!after_second.candidate_visible);

        // 6. Non-numeric Rime/TypeDuck tone letters (`yatv` -> 一, `yatqq` -> 日, `sikv` -> 色/識, `sikqq` -> 食)
        for (input, expected) in [("yatv", "一"), ("yatqq", "日"), ("sikqq", "食")] {
            let mut st = StepSnapshot::default();
            for b in input.as_bytes() {
                st = sess2.handle_ov_key(&mut rt2, *b as u32, 0, "");
            }
            assert_eq!(st.candidates[0], expected, "Tone-letter input '{input}' must filter to '{expected}', got {:?}", st.candidates);
            let cm = sess2.handle_ov_key(&mut rt2, KEY_RETURN, 0, "");
            assert_eq!(cm.committed_text, expected);
        }

        // 7. Inline literal/punctuation clause completion under default settings (zero deadlock):
        //    `sik` + `,` + `faan` + `1` -> commits `識，飯` (or `食，飯`) immediately;
        //    `sik` + Shift+A + `faan` + `1` -> commits `...A飯` immediately.
        {
            for b in b"sik" {
                sess2.handle_ov_key(&mut rt2, *b as u32, 0, "");
            }
            sess2.handle_ov_key(&mut rt2, b',' as u32, 0, "");
            let mut s_clause = StepSnapshot::default();
            for b in b"faan" {
                s_clause = sess2.handle_ov_key(&mut rt2, *b as u32, 0, "");
            }
            assert!(s_clause.candidate_visible && !s_clause.candidates.is_empty());
            let faan_idx = s_clause.candidates.iter().position(|c| c == "飯").unwrap();
            let cm_comma = sess2.handle_ov_key(&mut rt2, (b'1' + faan_idx as u8) as u32, 0, "");
            assert!(
                cm_comma.committed_text.ends_with("，飯") && !cm_comma.candidate_visible && cm_comma.composing_text.is_empty(),
                "Selecting final candidate after inline comma must auto-commit without looping, got committed={:?} composing={:?}",
                cm_comma.committed_text,
                cm_comma.composing_text
            );

            for b in b"sik" {
                sess2.handle_ov_key(&mut rt2, *b as u32, 0, "");
            }
            sess2.handle_ov_key(&mut rt2, b'A' as u32, MOD_SHIFT, "");
            let mut s_alpha_lit = StepSnapshot::default();
            for b in b"faan" {
                s_alpha_lit = sess2.handle_ov_key(&mut rt2, *b as u32, 0, "");
            }
            let faan_idx2 = s_alpha_lit.candidates.iter().position(|c| c == "飯").unwrap();
            let cm_lit = sess2.handle_ov_key(&mut rt2, (b'1' + faan_idx2 as u8) as u32, 0, "");
            assert!(
                cm_lit.committed_text.ends_with("A飯") && !cm_lit.candidate_visible && cm_lit.composing_text.is_empty(),
                "Selecting final candidate after Shift+Letter literal must auto-commit without looping, got {:?}",
                cm_lit.committed_text
            );
        }

        // 8. MoveCursorAfterSelection=true progressive selection (`sikfaan` -> `識` -> `飯` -> auto-commits `識飯`)
        //    and alphabetic CandidateSelectionKeys live badge masking (`·` unfocused -> `a..i` focused).
        fs::write(
            user_dir.join("com.keykeywin.KeyKey.SmartCantonese.plist"),
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<plist version=\"1.0\"><dict><key>MoveCursorAfterSelection</key><string>true</string></dict></plist>\n",
        )
        .unwrap();
        rt2.check_and_reload_config_if_needed(true, false);
        let mut s_mv = StepSnapshot::default();
        for b in b"sikfaan" {
            s_mv = sess2.handle_ov_key(&mut rt2, *b as u32, 0, "");
        }
        let sik_idx = s_mv.candidates.iter().position(|c| c == "識").unwrap();
        let after_mv1 = sess2.handle_ov_key(&mut rt2, (b'1' + sik_idx as u8) as u32, 0, "");
        assert!(after_mv1.committed_text.is_empty() && after_mv1.candidate_visible);
        let faan_mv_idx = after_mv1.candidates.iter().position(|c| c == "飯").unwrap();
        let after_mv2 = sess2.handle_ov_key(&mut rt2, (b'1' + faan_mv_idx as u8) as u32, 0, "");
        assert_eq!(
            after_mv2.committed_text, "識飯",
            "MoveCursorAfterSelection=true must auto-commit when progressive selection finishes"
        );
        assert!(!after_mv2.candidate_visible && after_mv2.composing_text.is_empty());

        fs::write(
            user_dir.join("com.keykeywin.KeyKey.SmartCantonese.plist"),
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<plist version=\"1.0\"><dict><key>CandidateSelectionKeys</key><string>asdfghjkl</string></dict></plist>\n",
        )
        .unwrap();
        rt2.check_and_reload_config_if_needed(true, false);
        let mut s_alpha_keys = StepSnapshot::default();
        for b in b"sik" {
            s_alpha_keys = sess2.handle_ov_key(&mut rt2, *b as u32, 0, "");
        }
        assert!(
            s_alpha_keys.selection_keys.iter().all(|&k| k == '\u{00B7}'),
            "Alphabetic selection keys must mask with '·' while unfocused in live Cantonese mode, got {:?}",
            s_alpha_keys.selection_keys
        );
        let s_alpha_focused = sess2.handle_ov_key(&mut rt2, KEY_DOWN, 0, "");
        assert_eq!(
            s_alpha_focused.selection_keys.first().copied(),
            Some('a'),
            "Focusing Cantonese candidate panel must restore alphabetic selection keys"
        );
        // First Esc closes focused panel while preserving preedit; second Esc clears preedit.
        sess2.handle_ov_key(&mut rt2, KEY_ESC, 0, "");
        sess2.handle_ov_key(&mut rt2, KEY_ESC, 0, "");

        // 9. Opt-in AllowNumericToneInput=true restores numeric tone digits (`yat6` -> 日)
        fs::write(
            user_dir.join("com.keykeywin.KeyKey.SmartCantonese.plist"),
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<plist version=\"1.0\"><dict><key>AllowNumericToneInput</key><string>true</string></dict></plist>\n",
        )
        .unwrap();
        rt2.check_and_reload_config_if_needed(true, false);
        let mut s_num = StepSnapshot::default();
        for b in b"yat6" {
            s_num = sess2.handle_ov_key(&mut rt2, *b as u32, 0, "");
        }
        assert_eq!(s_num.candidates[0], "日");
        let cm_num = sess2.handle_ov_key(&mut rt2, KEY_RETURN, 0, "");
        assert_eq!(cm_num.committed_text, "日");

        // 10. Opt-in UseSpaceAsFirstCandidateSelectionKey=true restores Space-sends-first-candidate
        fs::write(
            user_dir.join("com.keykeywin.KeyKey.SmartCantonese.plist"),
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<plist version=\"1.0\"><dict><key>UseSpaceAsFirstCandidateSelectionKey</key><string>true</string></dict></plist>\n",
        )
        .unwrap();
        rt2.check_and_reload_config_if_needed(true, false);
        let mut s_send = StepSnapshot::default();
        for b in b"sik" {
            s_send = sess2.handle_ov_key(&mut rt2, *b as u32, 0, "");
        }
        assert!(s_send.candidate_visible && s_send.candidates[0] == "識");
        let cm_space_send = sess2.handle_ov_key(&mut rt2, KEY_SPACE, 0, "");
        assert_eq!(
            cm_space_send.committed_text, "識",
            "UseSpaceAsFirstCandidateSelectionKey=true must commit highlighted candidate on Space"
        );

        drop(sess2);
        drop(rt2);
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn test_core_keykey_parity_defaults_frequency_override_and_symbols() {
        let root = std::env::temp_dir().join(format!(
            "keykey_rust_core_parity_{}_{}",
            std::process::id(),
            std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .unwrap()
                .as_nanos()
        ));
        let data_dir = root.join("data");
        let db_dir = data_dir.join("Databases");
        fs::create_dir_all(&db_dir).unwrap();

        let cj_table = CinTable::parse_str(
            "Generic-cj5-hk-cin",
            "%gen_inp\n%ename Cangjie5HK\n%tcname 倉頡五代（香港）\n%selkey 123456789\n%keyname begin\na 日\nb 月\n%keyname end\n%chardef begin\na 日\na 𨋢\nab 明\n%chardef end\n",
        )
        .unwrap();
        let mixed_punct = CinTable::parse_str(
            "Punctuations-cj-mixedwidth-cin",
            "%gen_inp\n%ename MixedPunct\n%keyname begin\n%keyname end\n%chardef begin\n, ，\n. 。\n; ;\n? ?\n< <\n< ,\n%chardef end\n",
        )
        .unwrap();
        let canned_xml = r#"<?xml version="1.0" encoding="UTF-8"?>
<plist version="1.0"><dict><key>CannedMessages</key><array>
  <dict>
    <key>Name</key><dict><key>en</key><string>Commmon</string><key>zh_TW</key><string>常用符號</string></dict>
    <key>IsSymbolButtonList</key><string>true</string>
    <key>Messages</key><array><string>，</string><string>。</string></array>
  </dict>
  <dict>
    <key>Name</key><dict><key>en</key><string>Emoji (Emoticons)</string><key>zh_TW</key><string>表情符號</string></dict>
    <key>IsSymbolButtonList</key><string>false</string>
    <key>Messages</key><array>
      <dict><key>Name</key><string>Happy Smile</string><key>Text</key><string>:-)</string></dict>
    </array>
  </dict>
</array></dict></plist>"#
            .to_string();

        let klm_bytes = crate::klm::build_klm_bytes(&crate::klm::KlmBuildInput {
            version: "2.1.0-core-parity".to_string(),
            unigrams: BTreeMap::new(),
            bigrams: Vec::new(),
            bpmf_fwd: BTreeMap::new(),
            bpmf_rev: BTreeMap::new(),
            tc2sc_stage0: BTreeMap::new(),
            tc2sc_stage1: BTreeMap::new(),
            system_cins: vec![cj_table, mixed_punct],
            assoc: BTreeMap::new(),
            canned_messages_xml: canned_xml,
        })
        .unwrap();
        fs::write(db_dir.join("KeyKeyLexicon.klm"), &klm_bytes).unwrap();

        let user_dir = root.join("user");
        let gen_dir = user_dir.join("DataTables").join("Generic");
        fs::create_dir_all(&gen_dir).unwrap();

        // Omitted `%selkey` and omitted `%auto_compose` -> must default to 10 keys (`1..9, 0`) & live ComposeWhileTyping=true!
        let hk_cin = "\
%gen_inp
%ename HK
%cname HK
%keyname begin
g g
o o
%keyname end
%chardef begin
go 高
go 告
go 稿
go 膏
go 糕
go 縞
go 槁
go 羔
go 咎
go 鎬
go 哥
%chardef end
";
        fs::write(gen_dir.join("HK.cin"), hk_cin).unwrap();
        fs::write(
            user_dir.join("UserCannedMessages.txt"),
            "Greeting\t多謝晒！\nStandalone snippet\n",
        )
        .unwrap();

        let mut rt = EngineRuntime::initialize(data_dir.clone(), user_dir.clone(), "zh_HK".to_string())
            .expect("init parity rt");

        // 1. OneKey disabled by default (`""`): backtick & tilde do NOT open OneKey!
        assert_eq!(rt.appearance_settings().one_key_trigger, "");
        let mut sess = EngineSession::new();
        sess.activate(&mut rt);
        let no_ok = sess.handle_ov_key(&mut rt, b'`' as u32, 0, "");
        assert!(!no_ok.candidate_visible && no_ok.composing_text.is_empty());

        // 2. Deduplicated symbol categories (no duplicate 常用標點), Emoji (label, value) preserved, UserCannedMessages.txt merged into 用戶自訂
        let cats = rt.symbol_categories();
        assert_eq!(cats[0].name, "常用符號", "Must not prepend duplicate 常用標點 when 常用符號 is present");
        let emoji = cats.iter().find(|c| c.name == "表情符號").expect("emoji cat");
        assert_eq!(emoji.labels[0], "Happy Smile");
        assert_eq!(emoji.items[0], ":-)");
        let user_def = cats.iter().find(|c| c.name == "用戶自訂").expect("user defined cat");
        assert_eq!(user_def.labels, vec!["Greeting", "Standalone snippet"]);
        assert_eq!(user_def.items, vec!["多謝晒！", "Standalone snippet"]);

        // 3. Custom HK.cin: live ComposeWhileTyping=true, 10 keys (1..9, 0), reading_range_utf16 set, and accumulated use_count ranking!
        assert!(rt.set_primary_input_method("Generic-HK-cin"));
        sess.handle_ov_key(&mut rt, b'g' as u32, 0, "");
        let s_go = sess.handle_ov_key(&mut rt, b'o' as u32, 0, "");
        assert!(s_go.candidate_visible, "Custom HK.cin must auto-compose live without plist");
        assert_eq!(s_go.composing_text, "go");
        assert_eq!(s_go.reading_range_utf16, (0, 2));
        assert_eq!(s_go.candidates.len(), 10);
        assert_eq!(s_go.selection_keys[9], '0');
        assert_eq!(s_go.candidates[9], "鎬");
        assert_eq!(s_go.page_count, 2);

        // Press '0' to pick 10th candidate ("鎬")
        let p0 = sess.handle_ov_key(&mut rt, b'0' as u32, 0, "");
        assert_eq!(p0.committed_text, "鎬");

        // Pick "稿" 3 times, then pick "告" 1 time -> "稿" (use_count=3) MUST stay ahead of "告" (use_count=1)!
        for _ in 0..3 {
            sess.handle_ov_key(&mut rt, b'g' as u32, 0, "");
            let st = sess.handle_ov_key(&mut rt, b'o' as u32, 0, "");
            let pos = st.candidates.iter().position(|c| c == "稿").unwrap();
            let key = st.selection_keys[pos] as u32;
            let cm = sess.handle_ov_key(&mut rt, key, 0, "");
            assert_eq!(cm.committed_text, "稿");
        }
        sess.handle_ov_key(&mut rt, b'g' as u32, 0, "");
        let st_before_gou = sess.handle_ov_key(&mut rt, b'o' as u32, 0, "");
        let gou_pos = st_before_gou.candidates.iter().position(|c| c == "告").unwrap();
        let cm_gou = sess.handle_ov_key(&mut rt, st_before_gou.selection_keys[gou_pos] as u32, 0, "");
        assert_eq!(cm_gou.committed_text, "告");

        sess.handle_ov_key(&mut rt, b'g' as u32, 0, "");
        let st_ranked = sess.handle_ov_key(&mut rt, b'o' as u32, 0, "");
        assert_eq!(st_ranked.candidates[0], "稿", "3x 稿 must outrank 1x more-recent 告 by accumulated use_count");
        assert_eq!(st_ranked.candidates[1], "告", "1x more-recent 告 must outrank 1x older 鎬 by recency tie-break");
        assert_eq!(st_ranked.candidates[2], "鎬");
        sess.handle_ov_key(&mut rt, KEY_ESC, 0, "");

        // 4. Cangjie UseOverrideTable (`Punctuations-cj-mixedwidth-cin`) + BIG-5 CP950 filter (`𨋢` hidden, `日` kept)
        fs::write(
            user_dir.join("com.keykeywin.KeyKey.Generic-cj5-hk-cin.plist"),
            r#"<?xml version="1.0" encoding="UTF-8"?>
<plist version="1.0"><dict>
  <key>UseOverrideTable</key><string>Punctuations-cj-mixedwidth-cin</string>
  <key>UseCharactersSupportedByEncoding</key><string>BIG-5</string>
</dict></plist>"#,
        )
        .unwrap();
        rt.check_and_reload_config_if_needed(true, false);
        assert!(rt.set_primary_input_method("Generic-cj5-hk-cin"));
        sess.deactivate(&mut rt);
        sess.activate(&mut rt);
        let ov_comma = sess.handle_ov_key(&mut rt, b',' as u32, 0, "");
        assert_eq!(ov_comma.committed_text, "，");
        let ov_semi = sess.handle_ov_key(&mut rt, b';' as u32, 0, "");
        assert_eq!(ov_semi.committed_text, ";", "Mixed-width override table must emit half-width ';'");
        // Typing 'a' + Space under BIG-5 filter must filter out non-Big5 Plane-2 `𨋢` and commit sole remaining `日`!
        sess.handle_ov_key(&mut rt, b'a' as u32, 0, "");
        let big5_only = sess.handle_ov_key(&mut rt, KEY_SPACE, 0, "");
        assert_eq!(big5_only.committed_text, "日");

        drop(sess);
        drop(rt);
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn test_live_generic_digit_radical_extension_beats_selkey() {
        let root = std::env::temp_dir().join(format!(
            "kk_engine_digit_rad_{}",
            std::process::id()
        ));
        let _ = fs::remove_dir_all(&root);
        let data_dir = root.join("data");
        let user_dir = root.join("user");
        fs::create_dir_all(data_dir.join("Databases")).unwrap();
        fs::create_dir_all(user_dir.join("DataTables").join("Generic")).unwrap();

        let klm_bytes = crate::klm::build_klm_bytes(&crate::klm::KlmBuildInput {
            version: "2.1.0-test".to_string(),
            unigrams: BTreeMap::new(),
            bigrams: Vec::new(),
            bpmf_fwd: BTreeMap::new(),
            bpmf_rev: BTreeMap::new(),
            assoc: BTreeMap::new(),
            tc2sc_stage0: BTreeMap::new(),
            tc2sc_stage1: BTreeMap::new(),
            system_cins: Vec::new(),
            canned_messages_xml: String::new(),
        })
        .unwrap();
        fs::write(data_dir.join("Databases").join("KeyKeyLexicon.klm"), &klm_bytes).unwrap();
        fs::write(
            user_dir.join("DataTables").join("Generic").join("DigitRad.cin"),
            "%gen_inp\n%ename DigitRad\n%cname 數字碼\n%keyname begin\na a\n0 0\n%keyname end\n%chardef begin\na 甲\na0 乙\n%chardef end\n",
        )
        .unwrap();
        fs::write(
            user_dir.join("com.keykeywin.KeyKey.plist"),
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<plist version=\"1.0\"><dict><key>PrimaryInputMethod</key><string>Generic-DigitRad-cin</string></dict></plist>",
        )
        .unwrap();

        let mut rt = EngineRuntime::initialize(data_dir, user_dir, "zh_HK".to_string()).unwrap();
        let mut sess = EngineSession::new();
        sess.activate(&mut rt);

        // Typing 'a' opens live panel (`甲`); typing '0' extends reading to `a0` (`乙`), Space commits `乙`.
        let st_a = sess.handle_ov_key(&mut rt, b'a' as u32, 0, "");
        assert!(st_a.candidate_visible && st_a.candidates == vec!["甲"]);
        let st_a0 = sess.handle_ov_key(&mut rt, b'0' as u32, 0, "");
        assert!(!st_a0.beep, "Digit radical '0' extending 'a' -> 'a0' must not beep as out-of-range selkey");
        assert!(st_a0.candidate_visible && st_a0.candidates == vec!["乙"]);
        let cm_eth = sess.handle_ov_key(&mut rt, KEY_SPACE, 0, "");
        assert_eq!(cm_eth.committed_text, "乙");

        // Pressing '1' (not a prefix extension) still selects candidate 1 (`甲`) directly.
        let st_a2 = sess.handle_ov_key(&mut rt, b'a' as u32, 0, "");
        assert!(st_a2.candidate_visible);
        let cm_jia = sess.handle_ov_key(&mut rt, b'1' as u32, 0, "");
        assert_eq!(cm_jia.committed_text, "甲");

        drop(sess);
        drop(rt);
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn test_cangjie3_head_star_tail_wildcard_uses_paired_quick_and_commonness() {
        let root = std::env::temp_dir().join(format!(
            "kk_engine_cj3_wc_{}",
            std::process::id()
        ));
        let _ = fs::remove_dir_all(&root);
        let data_dir = root.join("data");
        let user_dir = root.join("user");
        fs::create_dir_all(data_dir.join("Databases")).unwrap();
        fs::create_dir_all(&user_dir).unwrap();

        let cj3 = CinTable::parse_str(
            "Generic-cj-cin",
            "%gen_inp\n%ename Cangjie 3\n%cname 倉頡三代\n%endkey ?*#\n%keyname begin\no 人\nf 火\nn 弓\nh 竹\nv 女\na 日\n? ？\n* ＊\n# ＃\n%keyname end\n%chardef begin\n? ？\n* ＊\n* †\n# ＃\noaaf 罕\nof 伙\nonf 你\nohvf 係\nogf 焦\n%chardef end\n",
        )
        .unwrap();
        let quick3 = CinTable::parse_str(
            "Generic-simplex-cin",
            "%gen_inp\n%ename Quick 3\n%cname 速成三代\n%keyname begin\no 人\nf 火\n%keyname end\n%chardef begin\nof 伙\nof 你\nof 係\nof 焦\n%chardef end\n",
        )
        .unwrap();
        let mut unigrams = BTreeMap::new();
        unigrams.insert("@CR:焦".to_string(), vec![("ziu1".to_string(), -2.0f32, 0.0f32)]);
        let klm_bytes = crate::klm::build_klm_bytes(&crate::klm::KlmBuildInput {
            version: "2.3.1-test".to_string(),
            unigrams,
            bigrams: Vec::new(),
            bpmf_fwd: BTreeMap::new(),
            bpmf_rev: BTreeMap::new(),
            assoc: BTreeMap::new(),
            tc2sc_stage0: BTreeMap::new(),
            tc2sc_stage1: BTreeMap::new(),
            system_cins: vec![cj3, quick3],
            canned_messages_xml: String::new(),
        })
        .unwrap();
        fs::write(data_dir.join("Databases").join("KeyKeyLexicon.klm"), &klm_bytes).unwrap();
        fs::write(
            user_dir.join("com.keykeywin.KeyKey.plist"),
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<plist version=\"1.0\"><dict><key>PrimaryInputMethod</key><string>Generic-cj-cin</string></dict></plist>",
        )
        .unwrap();

        let mut rt = EngineRuntime::initialize(data_dir, user_dir, "zh_HK".to_string()).unwrap();
        let mut sess = EngineSession::new();
        sess.activate(&mut rt);

        // `o*f` + Space must prioritize paired Quick 3 (`of`) order: 伙, 你, 係, 焦 before rare 罕 (`oaaf`).
        for b in b"o*f" {
            sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        let st = sess.handle_ov_key(&mut rt, KEY_SPACE, 0, "");
        assert!(st.candidate_visible);
        assert_eq!(
            &st.candidates[..4],
            &["伙", "你", "係", "焦"],
            "Cangjie 3 `o*f` wildcard must prioritize paired Quick 3 (`of`) order ahead of rare `oaaf`, got {:?}",
            st.candidates
        );
        assert_eq!(st.candidates[4], "罕");
        sess.handle_ov_key(&mut rt, KEY_ESC, 0, "");

        // Exact single-char punctuation keys `?`, `*`, `#` must NOT expand as wildcards in Cangjie 3.
        let qm = sess.handle_ov_key(&mut rt, b'?' as u32, 0, "");
        assert_eq!(qm.committed_text, "？", "Idle `?` in Cangjie 3 must commit ？ rather than wildcard-expanding");
        let star = sess.handle_ov_key(&mut rt, b'*' as u32, 0, "");
        assert!(
            star.candidate_visible && star.candidates == vec!["＊", "†"],
            "Idle `*` in Cangjie 3 must present [＊, †] rather than scanning all entries, got {:?}",
            star.candidates
        );
        sess.handle_ov_key(&mut rt, KEY_ESC, 0, "");
        let hash = sess.handle_ov_key(&mut rt, b'#' as u32, 0, "");
        assert_eq!(hash.committed_text, "＃", "Idle `#` in Cangjie 3 must commit ＃");

        drop(sess);
        drop(rt);
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn test_cantonese_space_pages_despite_legacy_show_with_space_and_mid_cursor() {
        let root = std::env::temp_dir().join(format!(
            "kk_engine_canto_space_v231_{}",
            std::process::id()
        ));
        let _ = fs::remove_dir_all(&root);
        let data_dir = root.join("data");
        let user_dir = root.join("user");
        fs::create_dir_all(data_dir.join("Databases")).unwrap();
        fs::create_dir_all(&user_dir).unwrap();

        let mut unigrams = BTreeMap::new();
        let mut sik_entries = Vec::new();
        for (i, ch) in [
            "食", "識", "色", "式", "適", "息", "釋", "飾", "惜", "悉", "析", "昔", "熄", "錫",
            "拭", "軾", "嗇", "瘜", "皙", "奭",
        ]
        .iter()
        .enumerate()
        {
            sik_entries.push((ch.to_string(), -1.0f32 - (i as f32) * 0.1, 0.0f32));
        }
        unigrams.insert("@C:sik".to_string(), sik_entries);
        let faan_entries: Vec<(String, f32, f32)> = [
            "飯", "番", "反", "返", "煩", "範", "販", "犯", "凡", "帆", "繁", "翻",
        ]
        .iter()
        .enumerate()
        .map(|(i, ch)| (ch.to_string(), -1.0f32 - (i as f32) * 0.1, 0.0f32))
        .collect();
        unigrams.insert("@C:faan".to_string(), faan_entries);

        let klm_bytes = crate::klm::build_klm_bytes(&crate::klm::KlmBuildInput {
            version: "2.3.1-test".to_string(),
            unigrams,
            bigrams: Vec::new(),
            bpmf_fwd: BTreeMap::new(),
            bpmf_rev: BTreeMap::new(),
            assoc: BTreeMap::new(),
            tc2sc_stage0: BTreeMap::new(),
            tc2sc_stage1: BTreeMap::new(),
            system_cins: Vec::new(),
            canned_messages_xml: String::new(),
        })
        .unwrap();
        fs::write(data_dir.join("Databases").join("KeyKeyLexicon.klm"), &klm_bytes).unwrap();
        fs::write(
            user_dir.join("com.keykeywin.KeyKey.plist"),
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<plist version=\"1.0\"><dict><key>PrimaryInputMethod</key><string>SmartCantonese</string></dict></plist>",
        )
        .unwrap();
        // Legacy plist with ShowCandidateListWithSpace=true and default UseSpaceAsFirstCandidateSelectionKey=false
        fs::write(
            user_dir.join("com.keykeywin.KeyKey.SmartCantonese.plist"),
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<plist version=\"1.0\"><dict><key>RomanizationScheme</key><string>Yale</string><key>ShowCandidateListWithSpace</key><string>true</string></dict></plist>",
        )
        .unwrap();

        let mut rt = EngineRuntime::initialize(data_dir, user_dir, "zh_HK".to_string()).unwrap();
        let mut sess = EngineSession::new();
        sess.activate(&mut rt);

        let mut st = sess.handle_ov_key(&mut rt, b's' as u32, 0, "");
        for b in b"ik" {
            st = sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        assert!(st.candidate_visible && st.page_count >= 2 && st.current_page == 0);
        let p1 = sess.handle_ov_key(&mut rt, KEY_SPACE, 0, "");
        assert!(
            p1.committed_text.is_empty() && p1.candidate_visible && p1.current_page == 1,
            "First Space must flip page 0 -> 1 even when legacy ShowCandidateListWithSpace=true exists, got committed='{}' page={}/{}",
            p1.committed_text,
            p1.current_page,
            p1.page_count
        );
        sess.handle_ov_key(&mut rt, KEY_ESC, 0, "");
        sess.handle_ov_key(&mut rt, KEY_ESC, 0, "");

        // Mid-sentence cursor (`sikfaan` + Left -> cursor before end) must ALSO flip page 0 -> 1 on first Space
        for b in b"sikfaan" {
            st = sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        assert!(st.composing_text.chars().count() >= 2);
        let left = sess.handle_ov_key(&mut rt, KEY_LEFT, 0, "");
        assert!(left.candidate_visible && left.current_page == 0 && left.page_count >= 2);
        let mid_space = sess.handle_ov_key(&mut rt, KEY_SPACE, 0, "");
        assert!(
            mid_space.committed_text.is_empty() && mid_space.candidate_visible && mid_space.current_page == 1,
            "Mid-cursor Space in next-page mode must advance immediately to page 1, got committed='{}' page={}/{}",
            mid_space.committed_text,
            mid_space.current_page,
            mid_space.page_count
        );

        drop(sess);
        drop(rt);
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn test_generic_cin_leading_space_selkey_and_multipage_live_compose_space_paging() {
        let root = std::env::temp_dir().join(format!(
            "kk_engine_cin_space_v231_{}",
            std::process::id()
        ));
        let _ = fs::remove_dir_all(&root);
        let data_dir = root.join("data");
        let user_dir = root.join("user");
        fs::create_dir_all(data_dir.join("Databases")).unwrap();
        fs::create_dir_all(user_dir.join("DataTables").join("Generic")).unwrap();

        let klm_bytes = crate::klm::build_klm_bytes(&crate::klm::KlmBuildInput {
            version: "2.3.1-test".to_string(),
            unigrams: BTreeMap::new(),
            bigrams: Vec::new(),
            bpmf_fwd: BTreeMap::new(),
            bpmf_rev: BTreeMap::new(),
            assoc: BTreeMap::new(),
            tc2sc_stage0: BTreeMap::new(),
            tc2sc_stage1: BTreeMap::new(),
            system_cins: Vec::new(),
            canned_messages_xml: String::new(),
        })
        .unwrap();
        fs::write(data_dir.join("Databases").join("KeyKeyLexicon.klm"), &klm_bytes).unwrap();

        let cands = [
            "食", "識", "色", "式", "適", "息", "釋", "飾", "惜", "悉", "析", "昔", "熄", "錫",
            "拭", "軾", "嗇", "瘜", "皙", "奭", "餝", "穡",
        ];
        let mut cin_txt = String::from(
            "%gen_inp\n%ename HKTest\n%cname 香港粵語測試\n%selkey \" 123456789\"\n%keyname begin\ns s\ni i\nk k\n1 1\n%keyname end\n%chardef begin\n",
        );
        for ch in &cands {
            cin_txt.push_str(&format!("sik {}\n", ch));
        }
        // Add a prefix extension `sik1` so we also verify locking live_compose on page 1 lets '1' pick page 1's candidate!
        cin_txt.push_str("sik1 錯\n%chardef end\n");
        fs::write(user_dir.join("DataTables").join("Generic").join("HKTest.cin"), &cin_txt).unwrap();
        fs::write(
            user_dir.join("com.keykeywin.KeyKey.plist"),
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<plist version=\"1.0\"><dict><key>PrimaryInputMethod</key><string>Generic-HKTest-cin</string></dict></plist>",
        )
        .unwrap();
        fs::write(
            user_dir.join("com.keykeywin.KeyKey.Generic-HKTest-cin.plist"),
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<plist version=\"1.0\"><dict><key>ComposeWhileTyping</key><string>true</string><key>UseSpaceAsFirstCandidateSelectionKey</key><string>false</string></dict></plist>",
        )
        .unwrap();

        let mut rt = EngineRuntime::initialize(data_dir, user_dir, "zh_HK".to_string()).unwrap();
        let mut sess = EngineSession::new();
        sess.activate(&mut rt);

        let mut st = sess.handle_ov_key(&mut rt, b's' as u32, 0, "");
        for b in b"ik" {
            st = sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        assert!(st.candidate_visible && st.current_page == 0 && st.page_count >= 3);
        assert!(
            !st.selection_keys.contains(&' '),
            "generic_selection_keys must strip leading space from %selkey when UseSpaceAsFirstCandidateSelectionKey=false, got {:?}",
            st.selection_keys
        );

        let p1 = sess.handle_ov_key(&mut rt, KEY_SPACE, 0, "");
        assert!(
            p1.committed_text.is_empty() && p1.candidate_visible && p1.current_page == 1 && p1.candidate_in_control,
            "Space in custom .cin with leading-space %selkey and UseSpaceAsFirstCandidateSelectionKey=false must page 0 -> 1 and lock live_compose, got committed='{}' page={} in_control={}",
            p1.committed_text,
            p1.current_page,
            p1.candidate_in_control
        );

        let picked = sess.handle_ov_key(&mut rt, b'1' as u32, 0, "");
        assert_eq!(
            picked.committed_text, cands[9],
            "Pressing '1' on page 1 after Space paging must commit page 1's first candidate ({}), not extend prefix sik1",
            cands[9]
        );

        drop(sess);
        drop(rt);
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn test_lazy_cin_symbol_and_readonly_user_db_on_startup() {
        let root = std::env::temp_dir().join(format!("kk_lazy_startup_{}", std::process::id()));
        let _ = fs::remove_dir_all(&root);
        let data_dir = root.join("data");
        let user_dir = root.join("user");
        fs::create_dir_all(data_dir.join("Databases")).unwrap();
        fs::create_dir_all(&user_dir).unwrap();

        let cj5 = CinTable::parse_str(
            "Generic-cj5-hk-cin",
            "%ename Cangjie5\n%tcname 倉頡5代\n%selkey 123456789\n%keyname begin\na 日\n%keyname end\n%chardef begin\na 日\n%chardef end\n",
        )
        .unwrap();
        let q5 = CinTable::parse_str(
            "Generic-simplex5-hk-cin",
            "%ename Quick5\n%tcname 速成5代\n%selkey 123456789\n%keyname begin\na 日\n%keyname end\n%chardef begin\na 日\n%chardef end\n",
        )
        .unwrap();
        let klm_bytes = crate::klm::build_klm_bytes(&crate::klm::KlmBuildInput {
            version: "2.3.1-lazy".to_string(),
            unigrams: BTreeMap::new(),
            bigrams: Vec::new(),
            bpmf_fwd: BTreeMap::new(),
            bpmf_rev: BTreeMap::new(),
            assoc: BTreeMap::new(),
            tc2sc_stage0: BTreeMap::new(),
            tc2sc_stage1: BTreeMap::new(),
            system_cins: vec![cj5, q5],
            canned_messages_xml: "<?xml version=\"1.0\" encoding=\"UTF-8\"?><plist version=\"1.0\"><dict><key>CannedMessages</key><array><dict><key>Name</key><dict><key>en</key><string>Common</string><key>zh_TW</key><string>常用符號</string></dict><key>IsSymbolButtonList</key><string>true</string><key>Messages</key><array><string>，</string></array></dict></array></dict></plist>".to_string(),
        })
        .unwrap();
        fs::write(data_dir.join("Databases").join("KeyKeyLexicon.klm"), &klm_bytes).unwrap();

        let mut rt = EngineRuntime::initialize(data_dir, user_dir.clone(), "zh_HK".to_string())
            .expect("initialize ok");

        // 1. Neither SmartMandarinUserData.db nor UserData.db should be created on idle startup.
        assert!(
            !user_dir
                .join("OVIMMandarinPackage")
                .join("SmartMandarinUserData.db")
                .exists(),
            "idle startup must not create SmartMandarinUserData.db"
        );
        assert!(
            !user_dir.join("UserData.db").exists(),
            "idle startup must not open or create UserData.db before symbol_categories() is requested"
        );

        // 2. Listing available IMs & localized primary name must decode ZERO .cin %chardef tables.
        let ims = rt.available_input_methods();
        assert!(ims.iter().any(|i| i.identifier == "Generic-cj5-hk-cin" && i.localized_name == "倉頡5代"));
        assert!(ims.iter().any(|i| i.identifier == "Generic-simplex5-hk-cin" && i.localized_name == "速成5代"));
        let _ = rt.primary_input_method_localized_name();
        assert_eq!(
            rt.lexicon.decoded_system_cin_count(),
            0,
            "SmartCantonese startup + available_input_methods must decode 0 system .cin tables"
        );

        // 3. Requesting symbol_categories() lazily parses XML & returns categories.
        let cats = rt.symbol_categories();
        assert!(cats.iter().any(|c| c.name == "常用符號"));

        // 4. Switching to Generic-cj5-hk-cin and typing decodes ONLY that single .cin table (1 of 2).
        assert!(rt.set_primary_input_method("Generic-cj5-hk-cin"));
        let mut sess = EngineSession::new();
        sess.activate(&mut rt);
        let st = sess.handle_ov_key(&mut rt, b'a' as u32, 0, "");
        assert!(st.handled);
        assert_eq!(
            rt.lexicon.decoded_system_cin_count(),
            1,
            "Typing in Generic-cj5-hk-cin must lazily decode only 1 of 2 system .cin tables"
        );

        drop(sess);
        drop(rt);
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn test_wave2a_mru_before_truncate_space_stability_wildcard_cap_and_cin_precedence() {
        let root = std::env::temp_dir().join(format!("kk_wave2a_engine_{}", std::process::id()));
        let _ = fs::remove_dir_all(&root);
        // Intentionally name `z_data` > `a_user` lexicographically to prove `user_dir` overrides
        // `data_dir` regardless of alphabetical path / drive-letter order (`A-13#3`).
        let data_dir = root.join("z_data");
        let user_dir = root.join("a_user");
        fs::create_dir_all(data_dir.join("Databases")).unwrap();
        fs::create_dir_all(data_dir.join("DataTables").join("Generic")).unwrap();
        fs::create_dir_all(user_dir.join("DataTables").join("Generic")).unwrap();

        let mut unigrams = BTreeMap::new();
        unigrams.insert(
            "@C:sik".to_string(),
            vec![("食".to_string(), -1.5, 0.0), ("識".to_string(), -2.0, 0.0)],
        );
        unigrams.insert(
            "@C:faan".to_string(),
            vec![("飯".to_string(), -1.5, 0.0), ("返".to_string(), -2.0, 0.0)],
        );
        let klm_bytes = crate::klm::build_klm_bytes(&crate::klm::KlmBuildInput {
            version: "2.3.1-wave2a".to_string(),
            unigrams,
            bigrams: Vec::new(),
            bpmf_fwd: BTreeMap::new(),
            bpmf_rev: BTreeMap::new(),
            assoc: BTreeMap::new(),
            tc2sc_stage0: BTreeMap::new(),
            tc2sc_stage1: BTreeMap::new(),
            system_cins: Vec::new(),
            canned_messages_xml: String::new(),
        })
        .unwrap();
        fs::write(data_dir.join("Databases").join("KeyKeyLexicon.klm"), &klm_bytes).unwrap();

        // Shared `data_dir` table defines `ab -> 舊` while `user_dir` overrides `ab -> 壹..柒` (7 entries).
        fs::write(
            data_dir.join("DataTables").join("Generic").join("Overlap.cin"),
            "%gen_inp\n%ename Overlap\n%cname 舊版\n%selkey 123456789\n%keyname begin\na a\nb b\n%keyname end\n%chardef begin\nab 舊\n%chardef end\n",
        )
        .unwrap();
        fs::write(
            user_dir.join("DataTables").join("Generic").join("Overlap.cin"),
            "%gen_inp\n%ename Overlap\n%cname 用戶版\n%selkey 123456789\n%max_keystroke 3\n%keyname begin\na a\nb b\n%keyname end\n%chardef begin\nab 壹\nab 貳\nab 參\nab 肆\nab 伍\nab 陸\nab 柒\n%chardef end\n",
        )
        .unwrap();
        fs::write(
            user_dir.join("com.keykeywin.KeyKey.plist"),
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<plist version=\"1.0\"><dict><key>PrimaryInputMethod</key><string>Generic-Overlap-cin</string></dict></plist>",
        )
        .unwrap();
        fs::write(
            user_dir.join("com.keykeywin.KeyKey.Generic-Overlap-cin.plist"),
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<plist version=\"1.0\"><dict><key>ComposeWhileTyping</key><string>false</string><key>UseDynamicFrequency</key><string>true</string><key>SendFirstCandidateWithSpaceWithOnePageList</key><string>false</string><key>MatchZeroOrMoreChar</key><string>*</string></dict></plist>",
        )
        .unwrap();

        let mut rt = EngineRuntime::initialize(data_dir, user_dir.clone(), "zh_HK".to_string()).unwrap();
        let mut sess = EngineSession::new();
        sess.activate(&mut rt);

        // 1. A-13#3: `a_user` (`用戶版`) must override `z_data` (`舊版`).
        assert_eq!(rt.primary_input_method_localized_name(), "用戶版");

        // 2. A-11: On a single-page locked Generic panel (`pc == 1`), moving highlight to index 5 (`陸`)
        //    and pressing Space must NOT reset `cand_highlight` back to 0.
        sess.handle_ov_key(&mut rt, b'a' as u32, 0, "");
        sess.handle_ov_key(&mut rt, b'b' as u32, 0, "");
        let open = sess.handle_ov_key(&mut rt, KEY_SPACE, 0, "");
        assert!(open.candidate_visible && open.page_count == 1 && open.candidates.len() == 7);
        for _ in 0..5 {
            sess.handle_ov_key(&mut rt, KEY_DOWN, 0, "");
        }
        let after_space = sess.handle_ov_key(&mut rt, KEY_SPACE, 0, "");
        assert_eq!(
            after_space.highlighted_candidate_index, 5,
            "Space on a 1-page locked Generic panel must preserve cand_highlight instead of resetting to 0"
        );
        // Commit index 5 (`陸`, static index >= 4) so MRU promotes `陸` to #1!
        let cm_lu = sess.handle_ov_key(&mut rt, KEY_RETURN, 0, "");
        assert_eq!(cm_lu.committed_text, "陸");

        // 3. A-06: Type `ab` then `,` (punctuation auto-commit uses `limit = 4`): must commit MRU #1 `陸` + `，`
        //    even though `陸` sat at static index 5 >= 4!
        sess.handle_ov_key(&mut rt, b'a' as u32, 0, "");
        sess.handle_ov_key(&mut rt, b'b' as u32, 0, "");
        let auto_punct = sess.handle_ov_key(&mut rt, b',' as u32, 0, "");
        assert_eq!(
            auto_punct.committed_text, "陸，",
            "Punctuation auto-commit (limit=4) must promote MRU #1 candidate from static index >= 4 before truncating"
        );

        // 4. A-13#2: Wildcard buffer is capped at `max_radical_length + 2` (3 + 2 = 5); 6th `*` must beep!
        for _ in 0..5 {
            let step = sess.handle_ov_key(&mut rt, b'*' as u32, 0, "");
            assert!(!step.beep);
        }
        let overflow_wc = sess.handle_ov_key(&mut rt, b'*' as u32, 0, "");
        assert!(overflow_wc.beep, "Wildcard radical buffer must cap growth and beep past max_radical_length + 2");
        sess.handle_ov_key(&mut rt, KEY_ESC, 0, "");

        // 5. A-11: SmartCantonese `UseSpaceAsFirstCandidateSelectionKey=true` + `ShowCandidateListWithSpace=true`
        //    focuses the live panel on first Space and commits #1 on second Space.
        fs::write(
            user_dir.join("com.keykeywin.KeyKey.SmartCantonese.plist"),
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<plist version=\"1.0\"><dict><key>UseSpaceAsFirstCandidateSelectionKey</key><string>true</string><key>ShowCandidateListWithSpace</key><string>true</string></dict></plist>",
        )
        .unwrap();
        rt.check_and_reload_config_if_needed(true, false);
        assert!(rt.set_primary_input_method("SmartCantonese"));
        sess.deactivate(&mut rt);
        sess.activate(&mut rt);
        for b in b"sik" {
            sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        let sp1 = sess.handle_ov_key(&mut rt, KEY_SPACE, 0, "");
        assert!(
            sp1.committed_text.is_empty() && sp1.candidate_visible && sp1.candidate_in_control,
            "First Space with ShowCandidateListWithSpace=true must focus live Cantonese panel"
        );
        let sp2 = sess.handle_ov_key(&mut rt, KEY_SPACE, 0, "");
        assert_eq!(sp2.committed_text, "食", "Second Space must commit highlighted Cantonese candidate");

        // 6. B-19: `highlight_candidate_at_global_index` updates page & highlight without committing,
        //    and a single `select_candidate_at_page_index` commits only the selected syllable once
        //    on multi-syllable SmartCantonese (`sikfaan`).
        for b in b"sikfaan" {
            sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        let pre_hl = sess.snapshot(&rt, true);
        assert!(pre_hl.candidate_visible && pre_hl.all_candidates.len() >= 2);
        let expected_first = pre_hl.all_candidates[1].clone();
        let hl_step = sess.highlight_candidate_at_global_index(&mut rt, 1);
        assert!(
            hl_step.handled
                && hl_step.committed_text.is_empty()
                && hl_step.candidate_visible
                && hl_step.candidate_in_control
                && hl_step.current_page == 0
                && hl_step.highlighted_candidate_index == 1,
            "highlight_candidate_at_global_index(1) must move highlight without committing"
        );
        let fin1 = sess.select_candidate_at_page_index(&mut rt, hl_step.highlighted_candidate_index);
        assert!(
            fin1.handled && fin1.committed_text.is_empty() && fin1.candidate_visible,
            "First Finalize on multi-syllable SmartCantonese must pin syllable 1 and advance to syllable 2 (not double-commit)"
        );
        assert!(
            fin1.composing_text.starts_with(&expected_first),
            "Pinned syllable 1 ({}) must appear at start of composing_text ({})",
            expected_first,
            fin1.composing_text
        );
        let fin2 = sess.select_candidate_at_page_index(&mut rt, fin1.highlighted_candidate_index);
        assert!(
            fin2.handled && !fin2.candidate_visible && fin2.committed_text.starts_with(&expected_first),
            "Second Finalize must commit full 2-syllable SmartCantonese phrase cleanly"
        );

        drop(sess);
        drop(rt);
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn test_relaxhk_cin_bundle_lazy_variants_and_idle_digits() {
        const RELAXHK_RAW: &str = include_str!("../../DataTables/Relaxhk.cin");
        let mut relaxhk = CinTable::parse_str("Generic-Relaxhk-cin", RELAXHK_RAW)
            .expect("parse bundled Relaxhk.cin");
        relaxhk.ename = "RelaxHK".to_string();
        relaxhk.cname = "鬆馳粵拼".to_string();
        relaxhk.tcname = "鬆馳粵拼".to_string();
        relaxhk.scname = "松驰粤拼".to_string();

        let pair_count: usize = relaxhk.entries.values().map(|v| v.len()).sum();
        assert_eq!(pair_count, 11_671, "Bundled Relaxhk.cin must preserve all 11,671 %chardef pairs");
        assert_eq!(relaxhk.lookup_exact("ngo").first().map(|s| s.as_str()), Some("我"));
        assert_eq!(relaxhk.lookup_exact("an").first().map(|s| s.as_str()), Some("銀"));
        assert_eq!(relaxhk.lookup_exact("oi").first().map(|s| s.as_str()), Some("外"));
        assert_eq!(relaxhk.lookup_exact("bui").first().map(|s| s.as_str()), Some("背"));
        assert_eq!(relaxhk.lookup_exact("booi").first().map(|s| s.as_str()), Some("背"));
        assert_eq!(relaxhk.lookup_exact("chui").first().map(|s| s.as_str()), Some("取"));
        assert_eq!(relaxhk.lookup_exact("tsui").first().map(|s| s.as_str()), Some("取"));

        let root = std::env::temp_dir().join(format!("kk_relaxhk_bundle_{}", std::process::id()));
        let _ = fs::remove_dir_all(&root);
        let data_dir = root.join("data");
        let user_dir = root.join("user");
        fs::create_dir_all(data_dir.join("Databases")).unwrap();
        fs::create_dir_all(&user_dir).unwrap();

        let klm_bytes = crate::klm::build_klm_bytes(&crate::klm::KlmBuildInput {
            version: "1.0.6-test".to_string(),
            unigrams: BTreeMap::new(),
            bigrams: Vec::new(),
            bpmf_fwd: BTreeMap::new(),
            bpmf_rev: BTreeMap::new(),
            assoc: BTreeMap::new(),
            tc2sc_stage0: BTreeMap::new(),
            tc2sc_stage1: BTreeMap::new(),
            system_cins: vec![relaxhk],
            canned_messages_xml: String::new(),
        })
        .unwrap();
        fs::write(data_dir.join("Databases").join("KeyKeyLexicon.klm"), klm_bytes).unwrap();

        let mut rt = EngineRuntime::initialize(data_dir, user_dir, "zh_HK".to_string())
            .expect("init RelaxHK rt");
        assert_eq!(
            rt.lexicon.decoded_system_cin_count(),
            0,
            "available_input_methods must not decode Relaxhk.cin at startup"
        );
        let ims = rt.available_input_methods();
        assert_eq!(ims[1].identifier, "Generic-Relaxhk-cin");
        assert_eq!(ims[1].localized_name, "鬆馳粵拼");
        assert_eq!(rt.lexicon.decoded_system_cin_count(), 0);

        assert!(rt.set_primary_input_method("Generic-Relaxhk-cin"));
        let mut sess = EngineSession::new();
        sess.activate(&mut rt);

        // 1. Idle digits `1`..`6` (declared in legacy `%keyname`/`%endkey`) must pass through untouched.
        for d in b'1'..=b'6' {
            let st = sess.handle_ov_key(&mut rt, d as u32, 0, "");
            assert!(
                !st.handled && !st.beep && st.composing_text.is_empty() && st.committed_text.is_empty(),
                "Idle digit '{}' must pass through to host app in RelaxHK",
                d as char
            );
        }

        // 2. Typing `ngo` + `1` commits `我` (preserving Keith's exact #1 candidate).
        for b in b"ngo" {
            sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        let ngo_open = sess.snapshot(&rt, true);
        assert!(ngo_open.candidate_visible && ngo_open.candidates.first().map(|s| s.as_str()) == Some("我"));
        let ngo_commit = sess.handle_ov_key(&mut rt, b'1' as u32, 0, "");
        assert_eq!(ngo_commit.committed_text, "我");

        // 3. Space paging on multi-page `sung` (`送`, `餸`, `鬆`, ...) + pick `3` (`鬆`) + MRU promotion.
        for b in b"sung" {
            sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        let sung_p0 = sess.snapshot(&rt, true);
        assert!(sung_p0.candidate_visible && sung_p0.page_count >= 2 && sung_p0.candidates[2] == "鬆");
        let sung_p1 = sess.handle_ov_key(&mut rt, KEY_SPACE, 0, "");
        assert_eq!(sung_p1.current_page, 1, "Space must advance RelaxHK candidate page by default");
        let sung_back = sess.handle_ov_key(&mut rt, KEY_PAGE_UP, 0, "");
        assert_eq!(sung_back.current_page, 0);
        let sung_pick = sess.handle_ov_key(&mut rt, b'3' as u32, 0, "");
        assert_eq!(sung_pick.committed_text, "鬆");

        // Next typing of `sung` promotes `鬆` to #1 via dynamic frequency (MRU).
        for b in b"sung" {
            sess.handle_ov_key(&mut rt, *b as u32, 0, "");
        }
        let sung_mru = sess.snapshot(&rt, true);
        assert_eq!(sung_mru.candidates.first().map(|s| s.as_str()), Some("鬆"));
        sess.handle_ov_key(&mut rt, KEY_ESC, 0, "");

        // 4. Lazy-sound spelling variants (`an -> 銀`, `oi -> 外`, `booi`/`bui -> 背`, `chui`/`tsui -> 取`).
        for (keys, expected) in [
            ("an", "銀"),
            ("oi", "外"),
            ("booi", "背"),
            ("bui", "背"),
            ("chui", "取"),
            ("tsui", "取"),
        ] {
            for b in keys.as_bytes() {
                sess.handle_ov_key(&mut rt, *b as u32, 0, "");
            }
            let c = sess.handle_ov_key(&mut rt, b'1' as u32, 0, "");
            assert_eq!(c.committed_text, expected, "RelaxHK variant '{keys}' must produce '{expected}'");
        }

        drop(sess);
        drop(rt);
        let _ = fs::remove_dir_all(&root);
    }
}
