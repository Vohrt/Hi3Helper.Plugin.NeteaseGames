using System;
using System.Globalization;
using Hi3Helper.Plugin.Core;

namespace Hi3Helper.NeteaseGames.Core.Localization;

/// <summary>Supported UI languages for NetEase plugins (zero-reflection, NativeAOT safe).</summary>
public enum NeteaseGamesLang
{
    ZhCn,
    ZhTw,
    EnUs,
    JaJp,
    KoKr
}

/// <summary>
///     Compile-time 5-language localization catalog (<c>zh-CN</c>, <c>zh-TW</c>, <c>en-US</c>, <c>ja-JP</c>,
///     <c>ko-KR</c>) driven directly by the host's <see cref="SharedStatic.PluginLocaleCode"/>. Uses static switch
///     dispatch instead of <c>.resx</c> / <c>ResourceManager</c> so single-file <c>NoReflection</c> NativeAOT builds
///     never lose translations or emit satellite DLLs.
/// </summary>
public static class NeteaseGamesLocalization
{
    /// <summary>Resolves the active <see cref="NeteaseGamesLang"/> from <see cref="SharedStatic.PluginLocaleCode"/>.</summary>
    public static NeteaseGamesLang ResolveLanguage(string? locale = null)
    {
        string raw = (locale ?? SharedStatic.PluginLocaleCode ?? string.Empty).Trim().Replace('_', '-');
        if (string.IsNullOrEmpty(raw))
        {
            return NeteaseGamesLang.EnUs;
        }

        string lower = raw.ToLowerInvariant();
        if (lower == "zh" || lower.StartsWith("zh-", StringComparison.Ordinal))
        {
            if (lower.Contains("hant", StringComparison.Ordinal) ||
                lower is "zh-tw" or "zh-hk" or "zh-mo")
            {
                return NeteaseGamesLang.ZhTw;
            }

            return NeteaseGamesLang.ZhCn;
        }

        if (lower == "ja" || lower.StartsWith("ja-", StringComparison.Ordinal))
        {
            return NeteaseGamesLang.JaJp;
        }

        if (lower == "ko" || lower.StartsWith("ko-", StringComparison.Ordinal))
        {
            return NeteaseGamesLang.KoKr;
        }

        return NeteaseGamesLang.EnUs;
    }

    /// <summary>
    ///     Maps a Collapse locale code to the NetEase notice XML <c>&lt;url title="..."&gt;</c> language code
    ///     (<c>zh_CN</c>, <c>zh_TW</c>, <c>en_US</c>, <c>ja_JP</c>, <c>ko_KR</c>, etc.).
    /// </summary>
    public static string ResolveNoticeLanguageCode(string? locale = null)
    {
        string raw = (locale ?? SharedStatic.PluginLocaleCode ?? string.Empty).Trim().Replace('_', '-').ToLowerInvariant();
        if (string.IsNullOrEmpty(raw))
        {
            return "zh_CN";
        }

        if (raw == "zh" || raw.StartsWith("zh-", StringComparison.Ordinal))
        {
            return raw.Contains("hant", StringComparison.Ordinal) || raw is "zh-tw" or "zh-hk" or "zh-mo"
                ? "zh_TW"
                : "zh_CN";
        }

        int dash = raw.IndexOf('-');
        string primary = dash > 0 ? raw[..dash] : raw;
        return primary switch
        {
            "en" => "en_US",
            "ja" => "ja_JP",
            "ko" => "ko_KR",
            "es" => "es_ES",
            "de" => "de_DE",
            "fr" => "fr_FR",
            _    => "zh_CN"
        };
    }

    public static string Get(string key, string? locale = null)
    {
        NeteaseGamesLang lang = ResolveLanguage(locale);
        return key switch
        {
            // ---- Plugin & Region Metadata (Sea of Remnants) ----
            "SoR.PluginName" => lang switch
            {
                NeteaseGamesLang.ZhCn => "《遗忘之海》网易插件",
                NeteaseGamesLang.ZhTw => "《遺忘之海》網易外掛",
                NeteaseGamesLang.JaJp => "Sea of Remnants プラグイン",
                NeteaseGamesLang.KoKr => "Sea of Remnants 플러그인",
                _                     => "Sea of Remnants Plugin"
            },
            "SoR.PluginDesc" => lang switch
            {
                NeteaseGamesLang.ZhCn => "Collapse 启动器《遗忘之海》(Sea of Remnants) 网易独立插件，支持全新安装、增量更新、修复与直启。",
                NeteaseGamesLang.ZhTw => "Collapse 啟動器《遺忘之海》(Sea of Remnants) 網易獨立外掛，支援全新安裝、增量更新、修復與直啟。",
                NeteaseGamesLang.JaJp => "Collapse Launcher 用「Sea of Remnants（遺忘之海）」NetEase プラグイン（新規インストール・差分更新・修復・直接起動対応）。",
                NeteaseGamesLang.KoKr => "Collapse Launcher용 Sea of Remnants (NetEase) 플러그인 (신규 설치, 증분 업데이트, 복구 및 직접 실행 지원).",
                _                     => "Standalone NetEase Sea of Remnants (遗忘之海) plugin for Collapse Launcher with fresh install, delta update, repair, and direct launch."
            },
            "SoR.ZoneFullName.CN" => lang switch
            {
                NeteaseGamesLang.ZhCn => "遗忘之海（中国大陆）",
                NeteaseGamesLang.ZhTw => "遺忘之海（中國大陸）",
                NeteaseGamesLang.JaJp => "Sea of Remnants（中国大陸）",
                NeteaseGamesLang.KoKr => "Sea of Remnants (중국 본토)",
                _                     => "Sea of Remnants (Mainland China)"
            },
            "SoR.ZoneDesc" => lang switch
            {
                NeteaseGamesLang.ZhCn => "《遗忘之海》(Sea of Remnants) 是由网易 Joker 工作室开发的海洋奇幻开放世界 RPG。",
                NeteaseGamesLang.ZhTw => "《遺忘之海》(Sea of Remnants) 是由網易 Joker 工作室開發的海洋奇幻開放世界 RPG。",
                NeteaseGamesLang.JaJp => "「Sea of Remnants（遺忘之海）」は NetEase Joker Studio 開発の海洋ファンタジーオープンワールド RPG です。",
                NeteaseGamesLang.KoKr => "Sea of Remnants(유망지해)는 NetEase Joker Studio가 개발한 해양 판타지 오픈월드 RPG입니다.",
                _                     => "Sea of Remnants is a nautical fantasy open-world RPG developed and published by NetEase Games (Joker Studio)."
            },

            // ---- Settings Page ----
            "Settings.PageTitle" => lang switch
            {
                NeteaseGamesLang.ZhCn => "NetEase 插件设置",
                NeteaseGamesLang.ZhTw => "NetEase 外掛設定",
                NeteaseGamesLang.JaJp => "NetEase プラグイン設定",
                NeteaseGamesLang.KoKr => "NetEase 플러그인 설정",
                _                     => "NetEase Plugin Settings"
            },
            "Settings.LaunchSection" => lang switch
            {
                NeteaseGamesLang.ZhCn => "启动与运行",
                NeteaseGamesLang.ZhTw => "啟動與執行",
                NeteaseGamesLang.JaJp => "起動と実行",
                NeteaseGamesLang.KoKr => "실행 및 런타임",
                _                     => "Launch & Runtime"
            },
            "Settings.LaunchDesc" => lang switch
            {
                NeteaseGamesLang.ZhCn => "自定义客户端直启参数（渲染后端、着色器预编译缓存与登录态传递）。",
                NeteaseGamesLang.ZhTw => "自訂用戶端直啟參數（渲染後端、著色器預編譯快取與登入狀態傳遞）。",
                NeteaseGamesLang.JaJp => "クライアント直接起動時のグラフィック API、PSO プリキャッシュ、保存済みセッション適用を設定します。",
                NeteaseGamesLang.KoKr => "클라이언트 직접 실행 시 그래픽 API, PSO 프리캐시 및 저장된 로그인 세션 적용을 설정합니다.",
                _                     => "Customize direct-launch client options including graphics backend, PSO precache, and stored session hand-off."
            },
            "Settings.GraphicsApiTitle" => lang switch
            {
                NeteaseGamesLang.ZhCn => "图形 API",
                NeteaseGamesLang.ZhTw => "圖形 API",
                NeteaseGamesLang.JaJp => "グラフィックス API",
                NeteaseGamesLang.KoKr => "그래픽 API",
                _                     => "Graphics API"
            },
            "Settings.GraphicsApiDesc" => lang switch
            {
                NeteaseGamesLang.ZhCn => "选择直启客户端时附加的渲染后端参数（默认 DirectX 12；若自定义启动参数中已显式指定则以自定义参数为准）。",
                NeteaseGamesLang.ZhTw => "選擇直啟用戶端時附加的渲染後端參數（預設 DirectX 12；若自訂啟動參數中已顯式指定則以自訂參數為準）。",
                NeteaseGamesLang.JaJp => "起動時に渡す DirectX バックエンドを選択します（既定は DirectX 12。カスタム引数で明示指定した場合はそちらを優先）。",
                NeteaseGamesLang.KoKr => "실행 시 전달할 DirectX 백엔드를 선택합니다 (기본값 DirectX 12, 사용자 지정 인수가 있으면 우선 적용).",
                _                     => "Choose the DirectX backend flag passed on launch (defaults to DirectX 12; explicit custom start arguments take precedence)."
            },
            "Settings.GraphicsApiDx12" => lang switch
            {
                NeteaseGamesLang.ZhCn => "DirectX 12 (--dx12，官方默认)",
                NeteaseGamesLang.ZhTw => "DirectX 12 (--dx12，官方預設)",
                NeteaseGamesLang.JaJp => "DirectX 12 (--dx12・公式既定)",
                NeteaseGamesLang.KoKr => "DirectX 12 (--dx12, 공식 기본값)",
                _                     => "DirectX 12 (--dx12, Official Default)"
            },
            "Settings.GraphicsApiDx11" => lang switch
            {
                NeteaseGamesLang.ZhCn => "DirectX 11 (--dx11)",
                NeteaseGamesLang.ZhTw => "DirectX 11 (--dx11)",
                NeteaseGamesLang.JaJp => "DirectX 11 (--dx11)",
                NeteaseGamesLang.KoKr => "DirectX 11 (--dx11)",
                _                     => "DirectX 11 (--dx11)"
            },
            "Settings.PsoPrecacheTitle" => lang switch
            {
                NeteaseGamesLang.ZhCn => "启用着色器预编译缓存 (PSO Precache)",
                NeteaseGamesLang.ZhTw => "啟用著色器預編譯快取 (PSO Precache)",
                NeteaseGamesLang.JaJp => "PSO プリキャッシュを有効化",
                NeteaseGamesLang.KoKr => "PSO 프리캐시 활성화",
                _                     => "Enable PSO Shader Precache"
            },
            "Settings.PsoPrecacheDesc" => lang switch
            {
                NeteaseGamesLang.ZhCn => "控制启动参数 --use-pso-precache=1 / 0；建议开启以减少游玩时着色器编译卡顿。",
                NeteaseGamesLang.ZhTw => "控制啟動參數 --use-pso-precache=1 / 0；建議開啟以減少遊玩時著色器編譯卡頓。",
                NeteaseGamesLang.JaJp => "--use-pso-precache=1 / 0 を切り替えます。プレイ中のシェーダーコンパイルによるカクつきを抑えるため有効推奨です。",
                NeteaseGamesLang.KoKr => "--use-pso-precache=1 / 0 옵션을 전환합니다. 플레이 중 셰이더 컴파일 끊김을 줄이기 위해 활성화를 권장합니다.",
                _                     => "Controls --use-pso-precache=1 / 0 on launch. Keep enabled to minimize in-game shader compilation stutter."
            },
            "Settings.UseStoredSessionTitle" => lang switch
            {
                NeteaseGamesLang.ZhCn => "启动时注入已保存的 UniSDK 登录态",
                NeteaseGamesLang.ZhTw => "啟動時注入已儲存的 UniSDK 登入狀態",
                NeteaseGamesLang.JaJp => "保存済み UniSDK セッションを起動時に適用",
                NeteaseGamesLang.KoKr => "실행 시 저장된 UniSDK 로그인 세션 적용",
                _                     => "Apply Saved UniSDK Session on Launch"
            },
            "Settings.UseStoredSessionDesc" => lang switch
            {
                NeteaseGamesLang.ZhCn => "若本地存在经 DPAPI 加密保存的网易登录凭据，启动游戏时临时注入环境变量并在启动后立即清除。",
                NeteaseGamesLang.ZhTw => "若本機存在經 DPAPI 加密儲存的網易登入憑證，啟動遊戲時暫時注入環境變數並在啟動後立即清除。",
                NeteaseGamesLang.JaJp => "DPAPI 暗号化済みの NetEase セッションが存在する場合、起動時のみ環境変数へ一時適用します。",
                NeteaseGamesLang.KoKr => "DPAPI로 암호화된 NetEase 로그인 세션이 있는 경우 게임 실행 시에만 임시로 환경 변수에 적용합니다.",
                _                     => "Temporarily inject DPAPI-encrypted NetEase login tokens into the child game process environment when present."
            },
            "Settings.DownloadSection" => lang switch
            {
                NeteaseGamesLang.ZhCn => "下载与安装",
                NeteaseGamesLang.ZhTw => "下載與安裝",
                NeteaseGamesLang.JaJp => "ダウンロードとインストール",
                NeteaseGamesLang.KoKr => "다운로드 및 설치",
                _                     => "Download & Installation"
            },
            "Settings.DownloadDesc" => lang switch
            {
                NeteaseGamesLang.ZhCn => "控制安装、更新与修复时的并发下载线程数（全局限速由 Collapse 启动器统一控制）。",
                NeteaseGamesLang.ZhTw => "控制安裝、更新與修復時的並行下載執行緒數（全域限速由 Collapse 啟動器統一控制）。",
                NeteaseGamesLang.JaJp => "インストール・更新・修復時の同時ダウンロードスレッド数を調整します（速度制限は Collapse 本体の設定に従います）。",
                NeteaseGamesLang.KoKr => "설치, 업데이트 및 복구 시 동시 다운로드 스레드 수를 설정합니다 (속도 제한은 Collapse 설정을 따릅니다).",
                _                     => "Configure concurrent transfer workers for installs, updates, and repairs (speed limits follow Collapse's global throttler)."
            },
            "Settings.ParallelismTitle" => lang switch
            {
                NeteaseGamesLang.ZhCn => "最大并发下载数",
                NeteaseGamesLang.ZhTw => "最大並行下載數",
                NeteaseGamesLang.JaJp => "最大同時ダウンロード数",
                NeteaseGamesLang.KoKr => "최대 동시 다운로드 수",
                _                     => "Max Concurrent Downloads"
            },
            "Settings.ParallelismDesc" => lang switch
            {
                NeteaseGamesLang.ZhCn => "同时下载的分卷或增量文件数量（1–8，默认 4）。机械硬盘建议调低至 2–3。",
                NeteaseGamesLang.ZhTw => "同時下載的分卷或增量檔案數量（1–8，預設 4）。傳統硬碟建議調低至 2–3。",
                NeteaseGamesLang.JaJp => "同時に取得するチャンク／差分ファイル数（1–8、既定 4）。HDD 環境では 2–3 を推奨します。",
                NeteaseGamesLang.KoKr => "동시에 다운로드하는 샤드/파일 수 (1–8, 기본값 4). HDD 환경에서는 2–3을 권장합니다.",
                _                     => "Number of parallel shard/file download workers (1–8, default 4). Lower to 2–3 on mechanical drives."
            },
            "Settings.AppearanceSection" => lang switch
            {
                NeteaseGamesLang.ZhCn => "外观与背景",
                NeteaseGamesLang.ZhTw => "外觀與背景",
                NeteaseGamesLang.JaJp => "外観と背景",
                NeteaseGamesLang.KoKr => "외관 및 배경",
                _                     => "Appearance & Background"
            },
            "Settings.AppearanceDesc" => lang switch
            {
                NeteaseGamesLang.ZhCn => "自定义主页背景图片（留空则使用内置官方 1920×1080 主视觉，修改后重新进入游戏页生效）。",
                NeteaseGamesLang.ZhTw => "自訂主頁背景圖片（留空則使用內建官方 1920×1080 主視覺，修改後重新進入遊戲頁生效）。",
                NeteaseGamesLang.JaJp => "ホーム画面の背景画像をカスタマイズします（空欄時は内蔵の公式キービジュアルを使用。再読み込みで反映）。",
                NeteaseGamesLang.KoKr => "홈 화면 배경 이미지를 사용자 지정합니다 (비워두면 내장 공식 키 비주얼 사용, 게임 페이지 재진입 시 적용).",
                _                     => "Customize the home background image (leave empty to use the built-in official key visual; re-enter the game page to apply)."
            },
            "Settings.CustomBackgroundTitle" => lang switch
            {
                NeteaseGamesLang.ZhCn => "自定义背景图片来源",
                NeteaseGamesLang.ZhTw => "自訂背景圖片來源",
                NeteaseGamesLang.JaJp => "カスタム背景ソース",
                NeteaseGamesLang.KoKr => "사용자 지정 배경 소스",
                _                     => "Custom Background Source"
            },
            "Settings.CustomBackgroundDesc" => lang switch
            {
                NeteaseGamesLang.ZhCn => "可填写本地图片绝对路径（JPG/PNG/WebP）或 https:// 图片链接；留空恢复内置官方背景。",
                NeteaseGamesLang.ZhTw => "可填寫本機圖片絕對路徑（JPG/PNG/WebP）或 https:// 圖片連結；留空恢復內建官方背景。",
                NeteaseGamesLang.JaJp => "ローカル画像の絶対パス（JPG/PNG/WebP）または https:// URL を指定できます。空欄で公式背景に戻ります。",
                NeteaseGamesLang.KoKr => "로컬 이미지 절대 경로(JPG/PNG/WebP) 또는 https:// URL을 입력하세요. 비워두면 공식 배경으로 복원됩니다.",
                _                     => "Specify a local absolute image path (JPG/PNG/WebP) or an https:// image URL. Leave empty for the built-in artwork."
            },
            "Settings.CustomBackgroundPlaceholder" => lang switch
            {
                NeteaseGamesLang.ZhCn => "留空使用内置官方背景",
                NeteaseGamesLang.ZhTw => "留空使用內建官方背景",
                NeteaseGamesLang.JaJp => "空欄で内蔵公式背景を使用",
                NeteaseGamesLang.KoKr => "비워두면 내장 공식 배경 사용",
                _                     => "Leave empty for built-in artwork"
            },

            // ---- Operational Error Messages ----
            "Error.InsufficientDiskSpaceFmt" => lang switch
            {
                NeteaseGamesLang.ZhCn => "驱动器 '{0}' 剩余空间不足：需要 {1:F2} GiB（含 {2:F0} MiB 预留空间），当前可用 {3:F2} GiB。",
                NeteaseGamesLang.ZhTw => "磁碟機 '{0}' 可用空間不足：需要 {1:F2} GiB（含 {2:F0} MiB 預留空間），目前可用 {3:F2} GiB。",
                NeteaseGamesLang.JaJp => "ドライブ '{0}' の空き容量が不足しています（必要: {1:F2} GiB［予備 {2:F0} MiB 含む］、利用可能: {3:F2} GiB）。",
                NeteaseGamesLang.KoKr => "드라이브 '{0}'의 여유 공간이 부족합니다 (필요: {1:F2} GiB [여유분 {2:F0} MiB 포함], 사용 가능: {3:F2} GiB).",
                _                     => "Insufficient disk space on drive '{0}'. Required {1:F2} GiB (including {2:F0} MiB reserve), available {3:F2} GiB."
            },
            "Error.DirectoryBusyFmt" => lang switch
            {
                NeteaseGamesLang.ZhCn => "目录 '{0}' 正在执行另一项安装、更新、卸载或修复任务，请等待其完成后重试。",
                NeteaseGamesLang.ZhTw => "目錄 '{0}' 正在執行另一項安裝、更新、解除安裝或修復作業，請等待完成後重試。",
                NeteaseGamesLang.JaJp => "'{0}' では別のインストール・更新・アンインストールまたは修復が進行中です。",
                NeteaseGamesLang.KoKr => "'{0}'에서 다른 설치, 업데이트, 제거 또는 복구 작업이 진행 중입니다.",
                _                     => "Another install, update, uninstall, or repair operation is already active for '{0}'."
            },
            "Error.GameRunning" => lang switch
            {
                NeteaseGamesLang.ZhCn => "游戏正在运行中，请先关闭游戏后再执行更新、修复或卸载。",
                NeteaseGamesLang.ZhTw => "遊戲正在執行中，請先關閉遊戲後再進行更新、修復或解除安裝。",
                NeteaseGamesLang.JaJp => "ゲームが実行中です。終了してから更新・修復・アンインストールを行ってください。",
                NeteaseGamesLang.KoKr => "게임이 실행 중입니다. 게임을 종료한 후 업데이트, 복구 또는 제거를 진행하세요.",
                _                     => "The game is running. Close it before updating, repairing, or uninstalling."
            },

            _ => key
        };
    }

    public static string Format(string key, params object[] args) =>
        string.Format(CultureInfo.InvariantCulture, Get(key), args);
}
