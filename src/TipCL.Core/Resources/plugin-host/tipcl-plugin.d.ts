// Typings for TipCL Node plugins (host side) and their web views (client side). See docs/plugins/DESIGN.md.
// Usage: copy next to your sources, or `/// <reference path="tipcl-plugin.d.ts" />`.

// ─────────────────────────── shared ───────────────────────────

export type Dispose = () => void;

export type ContentPart =
  | { type: 'text'; text: string }
  | { type: 'image'; attachment: Attachment | { id: string } | string; mediaType?: string }
  | { type: 'image'; data: Uint8Array | ArrayBuffer | string; mediaType?: string };

export interface Attachment { id: string; mediaType: string; name?: string }

/** AI chat event (DESIGN §5). `time` mirrors `at` for DSH compatibility. */
export interface ChatEvent {
  seq: number;
  type: 'turn/start' | 'user/message' | 'assistant/delta' | 'assistant/reasoning' | 'assistant/message' | 'tool/start' | 'tool/result' | 'turn/end' | string;
  data?: any;
  at?: number;
  time?: number;
}

export interface LlmChunk {
  type: 'text-delta' | 'reasoning-delta' | 'tool-call' | 'finish' | string;
  text?: string;
  reason?: { kind: 'stop' | 'length' | 'error' | 'aborted' | string };
  usage?: any;
  [k: string]: any;
}

export interface LlmRequest {
  provider: string;
  model: string;
  system?: string;
  messages: { role: 'user' | 'assistant' | 'system' | string; content: string | ContentPart[]; [k: string]: any }[];
  maxTokens?: number;
  temperature?: number;
  reasoningEffort?: 'off' | 'low' | 'medium' | 'high' | string;
  tools?: any[];
  signal?: AbortSignal;
  [k: string]: any;
}

export interface AgentPreset {
  id: string;
  name: string;
  description?: string;
  order?: number;
  systemPrompt?: string;
  systemPromptFile?: string;
  replaceSystemPrompt?: boolean;
  includeRuntimeContext?: boolean;
  tools?: { include?: string[]; builtin?: boolean };
  maxRounds?: number;
  view?: string;
}

export interface UiSpecBase { id: string; label?: string; icon?: string; order?: number; view?: string }
export interface PageSpec extends UiSpecBase { view: string; group?: 'top' | 'more' }
export interface AiViewSpec extends UiSpecBase { view: string; presets?: string[] }
export interface DashCardSpec extends UiSpecBase { view: string; defaultW?: number; defaultH?: number }
/** 页面区块(`kind=block`):引用 id 是 `plugin:<扩展>:<id>`,扩展卸载后块保留、界面显示「不可用」。 */
export interface BlockSpec extends UiSpecBase { view: string; group?: string }
export interface OverlaySpec { id: string; view: string; width: number; height: number; anchor?: 'bottom-right' | 'bottom-left' | 'top-right' | 'top-left' | string; margin?: number; clickThrough?: boolean; visible?: boolean }
export interface ActionSpec { id: string; label: string; where: 'instance' | 'launch' | 'tray' | 'ai.input'; icon?: string }
/** 动作槽（v2 §1.1）。PLUGIN-UI-EXT 起与 {@link ButtonSpec} 相同，保留这个名字只为兼容。 */
export type ActionSlotSpec = ButtonSpec;

// ─────────────────────────── PLUGIN-UI-EXT（docs/plugins/扩展界面API.md，两版同一份） ───────────────────────────

/** 按钮挂载点。宿主未知的 slot 会被拒（invalid_args）。本版没有的界面位置照样能注册，只是不显示。 */
export type ButtonSlot =
  | 'titlebar' | 'launch.actions' | 'library.toolbar' | 'library.card' | 'instance.toolbar'
  | 'download.toolbar' | 'plugins.toolbar' | 'settings.toolbar' | 'saves.toolbar' | 'saves.world.row'
  | 'ai.input' | 'menu.library.card' | 'menu.plugins.card' | 'menu.world' | 'tray'
  /** 不出现在固定位置，只能被用户拖进自定义布局 */
  | 'layout';

export interface ButtonSpec {
  /** 本扩展内唯一 */
  id: string;
  slot: ButtonSlot | (string & {});
  label?: string;
  /** 单个字形字符或扩展目录内的图片路径 */
  icon?: string;
  tooltip?: string;
  /** 默认 100，越小越靠前 */
  order?: number;
  enabled?: boolean;
  visible?: boolean;
  badge?: string;
  /** 点击回调（不发给宿主）；context 含 slot 与该位置的上下文（如 instance） */
  onClick?: (context: { slot: string; [k: string]: any }) => any;
}
export type ButtonPatch = Partial<Pick<ButtonSpec, 'label' | 'icon' | 'tooltip' | 'order' | 'enabled' | 'visible' | 'badge'>>;

/** 可 await 的撤销函数：`const off = ctx.ui.actions.register(...)`；`off.dispose()` 或 `(await off)()`。 */
export type Registration = Promise<Dispose> & { dispose: Dispose };

export type SettingsFieldType = 'switch' | 'text' | 'password' | 'textarea' | 'number' | 'slider' | 'select' | 'button' | 'label';
export interface SettingsField {
  /** label 之外的类型必填 */
  key?: string;
  type: SettingsFieldType | 'boolean' | 'string' | 'integer' | 'dropdown' | 'enum' | (string & {});
  label?: string;
  description?: string;
  default?: any;
  placeholder?: string;
  min?: number;
  max?: number;
  step?: number;
  integer?: boolean;
  maxLength?: number;
  /** select：['a','b'] 或 [{value, label}] */
  options?: (string | number | { value: any; label?: string })[];
  /** button 字段的按钮文字 */
  buttonText?: string;
  disabled?: boolean;
  /** button 字段的点击回调（不发给宿主） */
  onClick?: (e: { key: string; section: string; values: Record<string, any> }) => any;
}
export interface SettingsSectionSpec { id: string; title?: string; description?: string; icon?: string; order?: number; fields: SettingsField[] }
export interface SettingsPageSpec { title?: string; description?: string; width?: number; height?: number; sections?: { title?: string; description?: string; fields: SettingsField[] }[]; fields?: SettingsField[] }
export interface SettingsChange { key?: string; value?: any; changes: Record<string, any>; values: Record<string, any>; source: 'ui' | 'plugin' }
export interface SettingsService {
  /** 启动器设置页「扩展设置」里的一个分组 */
  section(spec: SettingsSectionSpec): Registration;
  /** 扩展卡片「⋯ → 扩展设置」打开的独立设置窗口（每个扩展一个） */
  page(spec: SettingsPageSpec): Registration;
  get(): Promise<Record<string, any>>;
  get<T = any>(key: string): Promise<T>;
  /** 最近一次已知的全部值（同步） */
  values(): Record<string, any>;
  set(key: string, value: any): Promise<Record<string, any>>;
  set(values: Record<string, any>): Promise<Record<string, any>>;
  onChange(fn: (e: SettingsChange) => void): Dispose;
  onChange(key: string, fn: (e: SettingsChange) => void): Dispose;
  onButton(key: string, fn: (e: { key: string; section: string; values: Record<string, any> }) => any): Dispose;
}

// ─────────────────────────── host side ───────────────────────────

/** DSH-style parameter map, or a JSON Schema object. */
export type ToolParameters =
  | Record<string, { type: 'string' | 'integer' | 'number' | 'boolean' | 'array' | 'object' | 'json'; required?: boolean; description?: string; enum?: any[]; items?: any; properties?: any }>
  | { type: 'object'; properties?: Record<string, any>; required?: string[] };

export interface ToolExec {
  callId: string;
  chatId: string | null;
  /** DSH compat: `agent.id` is the chat id */
  agent: { id: string | null };
  /** aborted when the chat is stopped (TipCL `tool.cancel`) or the plugin unloads */
  signal: AbortSignal;
  /** text of the assistant message that contains this tool call */
  messageText: string;
}

export interface ToolDefinition<A = any, V = any> {
  name: string;
  description?: string;
  parameters?: ToolParameters;
  /** default 30 min on the TipCL side */
  timeoutMs?: number;
  label?: string;
  sideEffect?: 'none' | 'read' | 'network' | 'write_local' | 'delete' | 'launch';
  affectedPaths?: string[];
  /** turn the returned value into content parts (DSH `output.render`) */
  output?: { schema?: any; render?: (args: A, value: V) => ContentPart[] | Promise<ContentPart[]> };
  /** string → text; `{content, isError}` → used as is; anything else → JSON text (unless output.render) */
  execute(args: A, exec: ToolExec): V | Promise<V>;
}

export interface ConfigCell<T = any> { get(): T; set(value: T): void }
export type ConfigCells = Record<string, ConfigCell>;

export interface SessionView {
  id: string;
  readonly seq: number;
  readonly running: boolean;
  /** synchronous: events with seq > from */
  snapshotEvents(from?: number): ChatEvent[];
  send(text: string, opts?: { mode?: 'auto' | 'queue' | 'steer'; images?: any[] }): Promise<{ ok: boolean; mode?: string; error?: string }>;
  cancel(): Promise<any>;
  open(opts?: { view?: string }): Promise<any>;
  ready(): Promise<void>;
}

export interface LlmService {
  /** synchronous (cached) */
  listProviders(): { id: string; name: string }[];
  listModels(provider: string): Promise<{ id: string; name?: string }[]>;
  stream(req: LlmRequest): AsyncIterable<LlmChunk>;
  complete(req: LlmRequest): Promise<string>;
}
export interface CredentialsService {
  resolve(name: string): Promise<{ value: string } | undefined>;
  set(name: string, value: string | null): Promise<void>;
  status(): Promise<Record<string, { configured: boolean }>>;
  onChange(fn: (data: { name: string; configured: boolean }) => void): Dispose;
}
export interface SessionsService {
  get(chatId: string): SessionView | undefined;
  list(): Promise<{ chatId: string; title: string; preset?: string; updatedAt: any; running: boolean }[]>;
  create(opts?: { preset?: string; title?: string; view?: string; prompt?: string; open?: boolean }): Promise<{ chatId: string }>;
  send(chatId: string, text: string, opts?: { mode?: 'auto' | 'queue' | 'steer'; images?: any[] }): Promise<{ ok: boolean; mode?: string; error?: string }>;
  cancel(chatId: string): Promise<any>;
  open(chatId: string, opts?: { view?: string }): Promise<any>;
  state(chatId: string): Promise<{ running: boolean; seq: number }>;
  events(chatId: string, from?: number): Promise<{ seq: number; events: ChatEvent[] }>;
  subscribe(chatId: string, fn: (e: ChatEvent) => void): Dispose;
}

export interface TaskService {
  start(opts: { title: string; detail?: string; indeterminate?: boolean; total?: number } | string): Promise<{ taskId: string }>;
  progress(taskId: string, opts?: { progress?: number; done?: number; total?: number; detail?: string }): Promise<void>;
  finish(taskId: string, opts: { success: boolean; message?: string }): Promise<void>;
  cancel(taskId: string): Promise<void>;
  onCancel(fn: (taskId: string, data: any) => void): Dispose;
}

export interface WorldInfo {
  name: string;
  worldDir: string;
  gameDir: string;
  levelName: string;
  dataVersion: number;
  sizeBytes: number;
  lastWriteMs: number;
  locked: boolean;
  running: boolean;
}

export interface WorldsService {
  list(opts: { instance: string; version?: string } | string): Promise<WorldInfo[]>;
  info(opts: { instance: string; version?: string; world: string }): Promise<WorldInfo>;
  state(opts: { instance: string; version?: string; world: string }): Promise<{ locked: boolean; running: boolean }>;
}

export interface RouteSpec {
  /** may contain `*` wildcards; keep it under /api/<plugin-id>/ */
  path: string;
  methods?: string[];
  /** 'buffered' (default) or 'stream' (request.body is a live ReadableStream) */
  requestBody?: 'buffered' | 'stream';
  fetch(request: Request, extra: { plugin: string; signal: AbortSignal }): Response | Promise<Response>;
}

/** Host controls all page rendering, route navigation and network clients. */
export type PresentationRoute = 'launch' | 'library' | 'instance' | 'download' | 'ai' | 'multiplayer' | 'tasks';
export type PresentationCapability = `page.${PresentationRoute}` | 'slot.launch.news' | 'slot.download.sources';
export type ProviderRequirement = `${ProviderCapability}@${number}.${number}.${number}`;
export interface PresentationCard { title: string; text: string; route?: PresentationRoute; when?: string }
/** Data-only plans are interpreted by the host, never executed by a Node plugin. */
type LibraryMatch = 'phrase' | 'prefix' | 'tokens' | 'exact';
interface RuntimeStep {
  pool: 'managed' | 'system';
  pick: 'exact' | 'first' | 'nearest' | 'newest';
  /** Integer, 1 to 255. */
  minRequired?: number;
}
type SaveOrder = 'name' | 'oldest' | 'newest';
type SaveViewFact = 'version' | 'mode' | 'difficulty' | 'cheats' | 'lastPlayed' | 'size' | 'owner';
type SetupStep = 'directory' | 'runtime' | 'import' | 'ai' | 'tips';
type BackupCompression = 'optimal' | 'fast' | 'store';
type ModpackArchive = {
  compression: 'optimal' | 'fast' | 'store';
  overrides: ('config' | 'resourcepacks' | 'shaderpacks' | 'datapacks')[];
  bundleJars: boolean;
};
type ProviderSpec =
  | { capability: PresentationCapability; title: string; cards: PresentationCard[] }
  | { capability: 'service.download.search'; policy: 'modrinth' | 'curseforge' }
  /** Dedicated data-only package. Integer budgets: files 1..64, segments 1..16, splitMiB 8..1024. */
  | { capability: 'service.download.transfer'; files: number; segments: number; splitMiB: number }
  /** Dedicated read-only rules; aiLimit is an integer from 1 to 20. */
  | { capability: 'service.download.versions'; channels: ('release' | 'snapshot' | 'archive')[]; order: 'recent' | 'oldest' | 'source'; aiLimit: number }
  | { capability: 'service.catalog'; fallback: 'no-nearest-release' }
  /** Dedicated data-only package; every required asset is still verified. */
  | { capability: 'service.install.assets'; order: 'manifest' | 'hash' | 'small-first' }
  | { capability: 'service.news'; policy: 'cacheOnly' }
  /** Dedicated data-only package. Integers: width 320..1920, height 240..1080. Warnings and errors always appear. */
  | { capability: 'service.launch'; schema: 1; fullscreenFloor: [number, number]; showReady: boolean }
  /** Dedicated data-only display rule: no access to the duration ledger. */
  | ({ capability: 'service.playtime'; schema: 1 } &
      ({ mode: 'words'; showSecondsWithHours: boolean } | { mode: 'clock'; showSecondsWithHours: false }))
  | { capability: 'service.modpack.export'; mrpack: ModpackArchive; curseforge: ModpackArchive }
  /** Offline only. limit: integer 1..12. Does not write the cached rows. */
  | { capability: 'service.news'; limit: number; onePerVersion: boolean }
  | {
      capability: 'service.settings.search';
      focus: 'editor' | 'section';
      aliases?: Record<string, string>;
      groups?: Record<string, { key: string; terms: string }>;
      rules: {
        match?: 'exact' | 'prefix' | 'substring' | 'alias' | 'tokens';
        kind?: 'page' | 'group' | 'field'; scope?: string; compactAlias?: boolean;
        /** Integer, -1 to 99. */
        rank: number;
      }[];
    }
  | {
      capability: 'service.update.notice';
      /** Local hours [from, until), non-overlapping. Delay is in seconds, 0 to 300. */
      schedule: { from: number; until: number; delaySeconds: number }[];
      rules: { when: 'any' | 'preview' | 'major'; show: 'confirm' | 'toast' | 'skip' }[];
    }
  | {
      capability: 'service.instances';
      order: 'source' | 'name' | 'descending' | 'externalFirst';
      match: LibraryMatch; prioritize: string[];
    }
  | ({ capability: 'service.saves'; worlds: SaveOrder; backups: SaveOrder; match: LibraryMatch } & (
      { schema?: never; presentation?: never } |
      {
        /** Dedicated data-only package. Requires separate presentation review. */
        schema: 2; requires?: never;
        /** Each typed fact occurs once across tags and facts; the host retains private fields and actions. */
        presentation: { groupBy: 'instance' | 'saveScope'; tags: SaveViewFact[]; facts: SaveViewFact[] };
      }
    ))
  | {
      /** Dedicated package: no additional permissions. */
      capability: 'service.launch.workflow';
      stages: ['workspace', 'runtime'] | ['runtime', 'workspace']
        | ['workspace', 'beforeScript', 'runtime', 'afterScript']
        | ['workspace', 'runtime', 'beforeScript', 'afterScript']
        | ['runtime', 'workspace', 'beforeScript', 'afterScript'];
      defaults: ('globalMods' | 'savedServer' | 'downloadJava')[];
    }
  | {
      capability: 'service.install.loader';
      rules: ({
        recommend: 'stable' | 'stable-first' | 'first' | 'manual';
        /** Integer, 1 to 80. */
        preview?: number;
      } & (
        | { loader: 'forge'; sources?: 1 | 2 | 3 }
        | { loader: 'liteloader'; sources?: 1 | 2 }
        | { loader: 'fabric' | 'quilt' | 'neoforge' | 'optifine'; sources?: 1 }
      ) & ({ mc: string; members?: string[] } | { mc?: never; members?: never }))[];
    }
  | {
      capability: 'service.language';
      order: ['zh_CN', 'en'] | ['en', 'zh_CN'];
      default: 'zh_CN' | 'en'; fallback: 'zh_CN' | 'en';
      aliases: Record<string, 'zh_CN' | 'en'>;
      /** One to six unique keys from the host's bundled dictionaries. */
      preview: ('设置' | '启动游戏' | '下载任务' | '实例库' | '下载' | '模组' | '扩展')[];
    }
  | {
      capability: 'service.first.run';
      /** Each list contains distinct steps and must include runtime or directory. */
      initial: SetupStep[]; revisit: SetupStep[];
      /** At most three. Memory in MiB from 512 to 32768 in 256 MiB increments. */
      presets: { memory: number; isolation: 'all' | 'mods' | 'saves' | 'none' }[];
    }
  | {
      capability: 'service.saves.backup'; compression: BackupCompression;
      /** At most 16 rules. minBytes is an integer from 0 to 2^36. */
      rules: { kind: 'region' | 'media' | 'archive' | 'other'; minBytes: number; compression: BackupCompression }[];
    }
  | {
      capability: 'service.saves.restore';
      /** Up to 16 letters or digits; never a path. */
      copySuffix: string; require: 'any' | 'world' | 'level'; copyOnly: boolean;
      /** Default to a copy in the launcher UI without granting or revoking explicit overwrite. */
      preferCopy?: boolean;
    }
  | {
      capability: 'service.instances.copy';
      excludeFolders: ('logs' | 'crash-reports' | 'screenshots' | 'backups' | 'server-resource-packs')[];
      upgradeExtras: ('resourcepacks' | 'shaderpacks' | 'options' | 'servers')[];
    }
  | ({ capability: 'service.instances.repair' } & (
      | { client: 'installer'; maxCandidates: 0 }
      /** Integer, 1 to 32. */
      | { client: 'preferLocal' | 'requireLocal'; maxCandidates: number }
    ))
  | {
      capability: 'service.saves.import'; directory: 'recognized' | 'level';
      /** Integer, 0 to 64. Existing worlds cannot be overwritten by a manifest. */
      maxDepth: number; manualConflict: 'number' | 'refuse'; catalogConflict: 'number' | 'refuse';
    }
  | ({ capability: 'service.saves.copy'; source: 'directory' | 'level' } & (
      | { conflict: 'number' | 'refuse'; suffix?: never }
      /** One to sixteen letters or digits, appended only on an automatic name conflict. */
      | { conflict: 'suffix'; suffix: string }
    ))
  /** Community rules can require recovery, never permit permanent deletion. */
  | { capability: 'service.saves.remove'; backupBeforeRecycle: true; fallback: 'keep' }
  /** Numbering applies only when the caller chose a folder, not a filename. */
  | { capability: 'service.saves.export'; existing: 'refuse' | 'numberUnnamed' }
  | { capability: 'service.saves.backup.remove'; scope: 'rollbackOnly' | 'none' }
  | { capability: 'service.saves.datapack'; sharedFallback: boolean; existing: 'refuse' }
  | {
      capability: 'service.game.location';
      relative: boolean; create: boolean;
      details: ('current' | 'versions' | 'libraries' | 'assets')[];
    }
  | {
      capability: 'service.appearance';
      /** Must include 'palette'; each background needs exactly four #RRGGBB stops (light channels >= 192, dark <= 64). */
      sections: ('palette' | 'wallpaper' | 'window' | 'homepage')[];
      order: 'name' | 'light-first' | 'dark-first';
      motion: 'reduced' | 'user';
      /** 250 to 2000 milliseconds. */
      fpsSampleMs: number;
      backgrounds: Record<'eye' | 'warm' | 'mist', { light: string[]; dark: string[] }>;
    }
  | {
      capability: 'service.launch.account';
      schema: 1;
      /** Ascending enum order only; bound and requested are required, each source appears at most once. */
      steps: ('checkAgreement' | 'bound' | 'requested' | 'remembered' | 'active' | 'sole' | 'first')[];
    }
  | {
      capability: 'service.java.runtime';
      schema: 1; provision: boolean;
      /** Non-empty, at most 12 unique steps; provisioning requires a complete local search for both pools. */
      launch: RuntimeStep[]; installer: RuntimeStep[];
    }
  | {
      capability: 'service.crash.diagnosis';
      schema: 1;
      /** At most eight bands and 96 rules; signal/also/unless must be host observations and reason must match that signal. */
      bands: { signal: string; reason: string; also?: string[]; unless?: string[] }[][];
    }
  | {
      capability: 'service.playtime.summary';
      schema: 1; aggregate: 'ledger' | 'sum' | 'longestPerDay';
      /** The last rule is unconditional: only { include }. Ranges are 1..31536000 seconds, 0..3650 days, no duplicates. */
      rules: { minSeconds?: number; maxSeconds?: number; withinDays?: number; include: boolean }[];
    }
  | DownloadSearchProvider | CatalogManagementProvider | GlobalModsProvider | MarketBrowseProvider | CatalogFavoritesProvider | CatalogFilesProvider | CatalogExportProvider;
export type ProviderCapability = ProviderSpec['capability'];
export type ProviderDeclaration = ProviderSpec & { requires?: ProviderRequirement[] };
export interface DownloadSearchProvider {
  capability: 'service.download.search';
  requires?: ProviderRequirement[];
  /** One or both, in priority order. Explicit source selection and world support take precedence. */
  sources: ['modrinth'] | ['curseforge'] | ['modrinth', 'curseforge'] | ['curseforge', 'modrinth'];
  /** 1..30 per eligible source, 1..60 overall. */
  perSource: number;
  limit: number;
  rank: 'relevance' | 'downloads' | 'source';
  merge: 'project' | 'title-author';
}
export interface CatalogManagementProvider {
  capability: 'service.catalog.manage';
  order: 'native' | 'reverse';
  disabledFirst: boolean;
  actions: ('enable' | 'disable' | 'delete-mod' | 'delete-content' | 'remove-pack' | 'open-mods')[];
}

export interface GlobalModsProvider {
  capability: 'service.mods.global';
  requires?: ProviderRequirement[];
  order: 'native' | 'disabled-first';
  inject: 'enabled' | 'none';
  excludePrefixes: string[];
  actions: ('enable' | 'disable' | 'open')[];
}

/** First flag has the highest priority. Empty keeps the original tie order. No duplicates. */
export interface MarketBrowseProvider {
  capability: 'service.market.browse';
  cards: ('updates' | 'installed' | 'declarative')[];
  index: ('updates' | 'installed' | 'declarative')[];
}
export interface CatalogFavoritesProvider {
  capability: 'service.catalog.favorites';
  requires?: ProviderRequirement[];
  /** Most significant first. Exact ties keep the saved order. */
  order: ('source' | 'name' | 'kind')[];
  legacy: 'inline' | 'last';
  insert: 'first' | 'last';
}
export interface CatalogFilesProvider {
  capability: 'service.catalog.files';
  requires?: ProviderRequirement[];
  /** Most significant first; no duplicates. Empty preserves source ordering. */
  order: ('release' | 'downloads' | 'date')[];
  unknownLabels: 'include' | 'exclude';
  retryUnfiltered: boolean;
  /** Integer, 1–200. Does not truncate API results. */
  visibleRows: number;
  details?: Array<"summary" | "author" | "tags" | "updated">;
}
export interface CatalogExportProvider {
  capability: 'service.catalog.export';
  requires?: ProviderRequirement[];
  rememberDestination: boolean;
  duplicates: 'once' | 'keep';
  /** One {n} placeholder and only space, hyphen, underscore or parenthesis delimiters. */
  collision: string;
  files: Record<'mod' | 'shader' | 'resourcepack' | 'datapack', { as: 'copy' | 'zip'; prefix?: string }>
    & { world: { as: 'zip'; prefix?: string } };
}
export interface DeclarativeManifest {
  runtime: 'declarative'; id: string; name?: string; description?: string; author?: string; version: string;
  engines?: { tipcl: string }; permissions: ProviderCapability[];
  config?: Record<string, { type: 'boolean'; label: string; description?: string; default: boolean }>;
  contributes: { providers: ProviderDeclaration[] };
}
export type NodeProviderCapability = PresentationCapability | 'service.download.search' | 'service.news';
export interface ProviderStatus {
  readonly capability: NodeProviderCapability;
  readonly provider: string;
  readonly version: string;
  readonly hostVersion: string | null;
  readonly selected: boolean;
}

export interface PluginContext {
  /** Available only to approved isolated providers. No activation or selection API. */
  readonly composition?: { describe(capability: NodeProviderCapability): Promise<ProviderStatus> };
  readonly id: string;
  readonly manifest: any;
  readonly paths: { plugin: string; data: string; cache: string; logs: string };
  effect(setup: () => void | Dispose | { dispose(): void }, label?: string): Dispose;
  /** Ask TipCL to unload and reload this plugin (`plugin.reload`). */
  reload(): Promise<void>;
  capabilities(): Promise<{ sdkVersion: string; launcherMethods: string[]; nativeDotnetUi: boolean;
    hostModes: string[]; migration: boolean; crossProcessServices: boolean;
    lockedNpm: boolean; explicitEnable: boolean; confirmWrites: boolean }>;
  logger: { debug(...a: any[]): void; info(...a: any[]): void; warn(...a: any[]): void; error(...a: any[]): void };
  get(name: 'llm'): LlmService;
  get(name: 'credentials'): CredentialsService;
  get(name: 'sessions'): SessionsService;
  get<T = any>(name: string): T | undefined;
  provide(name: string, service: any): Dispose;
  inject(names: string[], callback: (ctx: PluginContext) => void): Dispose;
  tools: { register(tool: ToolDefinition): Dispose };
  presets: { register(preset: AgentPreset): Dispose };
  connection: { fetch: { register(spec: RouteSpec): Dispose } };
  attachments: { saveImages(images: { data: Uint8Array | ArrayBuffer | string; mediaType?: string; name?: string }[]): Promise<Attachment[]> };
  /** 长任务：真的进启动器任务列表（需要 `tasks` 权限）。 */
  tasks: TaskService;
  /** 世界发现：路径按版本隔离算，带锁状态与运行状态（需要 `worlds` 权限）。 */
  worlds: WorldsService;
  launcher: { call<T = any>(method: string, kwargs?: Record<string, any> | any[]): Promise<T>; on(topic: string, fn: (data: any, topic: string) => void): Dispose };
  events: { on(topic: string, fn: (data: any, topic: string) => void): Dispose };
  hooks: {
    register(hook: 'launch.before', fn: (data: { instance: string; version: string; javaPath: string; jvmArgs: string[]; gameArgs: string[]; env: Record<string, string>; account: { name: string; type: string } }) => any, opts?: { priority?: number }): Dispose;
    register(hook: string, fn: (data: any) => any, opts?: { priority?: number }): Dispose;
  };
  config: { get(): Record<string, any>; set(key: string, value: any): Promise<void>; onChange(fn: (key: string, value: any, all: Record<string, any>) => void): Dispose };
  ui: {
    page(spec: PageSpec): Dispose;
    aiView(spec: AiViewSpec): Dispose;
    dashCard(spec: DashCardSpec): Dispose;
    /** 页面区块:块引用 id = `plugin:<扩展>:<id>`;卸载后块保留、显示「不可用」。 */
    block(spec: BlockSpec): Dispose;
    overlay(spec: OverlaySpec): Dispose;
    settings(spec: { view: string }): Dispose;
    action(spec: ActionSpec, handler: (context: any) => void): Dispose;
    /** 运行时按钮挂载点注册（等价于 manifest `contributes.actions`）；id 重复 → conflict。 */
    actions: {
      register(spec: ButtonSpec): Registration;
      /** 只能改 label / icon / tooltip / order / enabled / visible / badge */
      update(id: string, patch: ButtonPatch): Promise<void>;
      unregister(id: string): Promise<void>;
    };
    /** = actions.register({...spec, onClick}) */
    button(spec: Omit<ButtonSpec, 'onClick'>, onClick?: ButtonSpec['onClick']): Registration;
    /** 按钮被点击（宿主定向发 `ui.action`，不等待扩展返回）。context 随 slot 不同，世界行上含 instance / version / gameDir / world / worldDir。 */
    onAction(fn: (e: { type: 'ui.action'; action: string; slot: string; context: { slot?: string; instance?: string; version?: string; gameDir?: string; world?: string; worldDir?: string; [k: string]: any } }) => void): Dispose;
    toast(text: string, kind?: 'info' | 'success' | 'warn' | 'error'): Promise<void>;
    confirm(title: string, text: string, opts?: { ok?: string; cancel?: string }): Promise<boolean>;
    prompt(title: string, text: string, opts?: { placeholder?: string; default?: string }): Promise<string | null>;
    openPage(page: string): Promise<void>;
    openExternal(url: string): Promise<void>;
    overlayUpdate(id: string, patch: { visible?: boolean; width?: number; height?: number; anchor?: string; clickThrough?: boolean }): Promise<void>;
    onEvent(fn: (e: { kind: string; id: string; event: string; data: any }) => void): Dispose;
    viewUrl(view: string, kind?: string, id?: string): string;
  };
  /** PLUGIN-UI-EXT 扩展设置（宿主原生渲染、宿主持久化） */
  settings: SettingsService;
  /** DSH compat: unknown properties resolve like ctx.get(name) */
  [service: string]: any;
}

/** Shape of a `main` entry module. */
export interface PluginModule {
  name?: string;
  /** services required before apply (built-ins or provided by other plugins) */
  inject?: string[] | { required?: string[]; optional?: string[] };
  apply(ctx: PluginContext, config: ConfigCells): void | Promise<void>;
}

// ─────────────────────────── client side (browser) ───────────────────────────

export interface Tipcl {
  plugin: { id: string; version: string; dir: string; name?: string };
  surface: { kind: 'page' | 'aiView' | 'dashCard' | 'block' | 'overlay' | 'settings' | string; id: string };
  props: Record<string, any>;
  /** Locale in effect when this view was opened. */
  lang: string;
  theme: { mode: 'light' | 'dark'; colors: { bg: string; fg: string; card: string; border: string; accent: string; muted: string; danger: string; [k: string]: string }; font: string; onChange(fn: (t: Tipcl['theme']) => void): Dispose };
  call<T = any>(method: string, params?: Record<string, any>): Promise<T>;
  events: { on(topic: string, fn: (data: any, topic: string) => void): Dispose };
  ai: {
    createChat(opts?: { preset?: string; view?: string; prompt?: string; open?: boolean; title?: string }): Promise<{ chatId: string }>;
    send(chatId: string, text: string, opts?: { mode?: 'auto' | 'queue' | 'steer'; images?: any[] }): Promise<{ ok: boolean; mode?: string; error?: string }>;
    cancel(chatId: string): Promise<any>;
    open(chatId: string, opts?: { view?: string }): Promise<any>;
    list(): Promise<any[]>;
    events(chatId: string, from?: number): Promise<{ seq: number; events: ChatEvent[] }>;
    subscribe(chatId: string, fn: (e: ChatEvent) => void, opts?: { from?: number }): Dispose;
    state(chatId: string): Promise<{ running: boolean; seq: number }>;
  };
  llm: { providers(): Promise<{ id: string; name: string }[]>; models(provider: string): Promise<{ id: string; name?: string }[]> };
  credentials: { status(): Promise<Record<string, { configured: boolean }>>; set(name: string, value: string | null): Promise<void>; onChange(fn: (d: { name: string; configured: boolean }) => void): Dispose };
  config: { get(): Promise<Record<string, any>>; set(key: string, value: any): Promise<void>; onChange(fn: (key: string, value: any) => void): Dispose };
  settings: { get(key?: string): Promise<any>; set(key: string | Record<string, any>, value?: any): Promise<Record<string, any>>; onChange(fn: (e: SettingsChange) => void): Dispose };
  nav: { open(page: string): Promise<void> };
  ui: {
    toast(text: string, kind?: string): Promise<void>;
    confirm(title: string, text: string, opts?: any): Promise<boolean>;
    confirm(options: { title: string; text: string; ok?: string; cancel?: string }): Promise<boolean>;
    prompt(title: string, text: string, opts?: any): Promise<string | null>;
    prompt(options: { title: string; text: string; placeholder?: string; default?: string }): Promise<string | null>;
    openExternal(url: string): Promise<void>;
  };
  overlay: { update(patch: { visible?: boolean; width?: number; height?: number; anchor?: string; clickThrough?: boolean }): Promise<void> };
  launcher: { call<T = any>(method: string, kwargs?: Record<string, any> | any[], args?: any[]): Promise<T> };
  asset(path: string): string;
  route(path: string): string;
}

export interface ClientUi {
  tipcl: Tipcl;
  view(name: string, mount: (el: HTMLElement, props: Record<string, any> & { chatId?: string; kind: string; id: string }, tipcl: Tipcl) => void | Dispose | Promise<void | Dispose>): Dispose;
  css(text: string): Dispose;
}

/** Shape of the `client` module. */
export interface ClientModule { apply(ui: ClientUi, tipcl: Tipcl): void | Promise<void> }

// `import { defineTool } from 'tipcl:tools'` (also `@deepseek-ai/dsh-tools`) — mapped by the host.
declare module 'tipcl:tools' {
  export function defineTool<T extends import('./tipcl-plugin').ToolDefinition>(tool: T): T;
  export function definePreset<T>(preset: T): T;
  export function definePlugin<T>(plugin: T): T;
  export function text(value: string): { type: 'text'; text: string }[];
  export function image(source: any, mediaType?: string): any;
}
