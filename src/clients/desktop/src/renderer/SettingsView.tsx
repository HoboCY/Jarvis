import { useState } from "react";
import {
  Alert,
  Button,
  Card,
  Descriptions,
  Divider,
  Input,
  Segmented,
  Select,
  Space,
  Switch,
  Tag,
  Typography
} from "antd";
import {
  Activity,
  ArrowLeft,
  BookOpen,
  Brain,
  Clock,
  FolderOpen,
  Mail,
  Mic,
  Palette,
  Play,
  Plug,
  Plus,
  RefreshCw,
  Search,
  Smartphone,
  Sparkles,
  Trash2,
  Upload
} from "lucide-react";
import type { DesktopActionState } from "./control-panel.js";
import type { DesktopDiagnostics } from "./diagnostics.js";
import {
  desktopDeviceAudioLabel,
  desktopDeviceStatusLabel,
  type DesktopDevice
} from "./device-status.js";
import type { MobilePairing } from "./mobile-pairing.js";
import type { DesktopRealtimeStatus, DesktopRealtimeWakeState } from "./realtime.js";

const { Title, Text } = Typography;

export type SettingsTab = "email" | "mcp" | "skills" | "routines" | "memory" | "knowledge" | "workspace" | "appearance" | "voice" | "system";

export type SettingsKnowledgeStatus = {
  documentCount: number;
  chunkCount: number;
  embeddedChunkCount: number;
  folderSourceCount: number;
  activeMemoryCount: number;
  embeddedMemoryCount: number;
  embeddingConfigured: boolean;
  embeddingProvider: string;
  embeddingModel: string | null;
};

export type SettingsKnowledgeDocument = {
  id: string;
  folderSourceId: string | null;
  sourceKind: string;
  title: string;
  contentType: string;
  sourceRef: string | null;
  tags: string[];
  chunkCount: number;
  contentLength: number;
  status: string;
  lastError: string | null;
  createdAtMs: number;
  updatedAtMs: number;
};

export type SettingsKnowledgeSearchHit = {
  documentId: string;
  chunkId: string;
  documentTitle: string;
  sourceKind: string;
  sourceRef: string | null;
  headingPath: string | null;
  chunkIndex: number;
  snippet: string;
  score: number;
  ftsScore: number | null;
  vectorScore: number | null;
  tags: string[];
};

export type SettingsKnowledgeFolder = {
  id: string;
  name: string;
  rootPath: string;
  includeExtensions: string[];
  enabled: boolean;
  autoSyncIntervalMinutes: number;
  lastSyncedAtMs: number | null;
  lastSyncSummary: string | null;
  lastSyncError: string | null;
  createdAtMs: number;
  updatedAtMs: number;
};

export type SettingsKnowledgeNoteUpsertInput = {
  documentId?: string;
  title: string;
  content: string;
  tags?: string[];
};

export type SettingsKnowledgeUploadInput = {
  fileName: string;
  contentType: string;
  base64Data: string;
  title?: string | null;
  tags?: string[];
};

export type SettingsKnowledgeFolderUpsertInput = {
  sourceId?: string;
  name: string;
  rootPath: string;
  includeExtensions?: string[];
  enabled: boolean;
  autoSyncIntervalMinutes: number;
};
export type ThemePreference = "dark" | "light" | "system";

export type SettingsSkillItem = {
  id: string;
  slug: string;
  title: string;
  description: string;
  instructionsMarkdown: string;
  runtimeKind: "none" | "python3" | "node" | "bash";
  scriptContent: string | null;
  requiredSecrets: string[];
  trustMode: "requireApproval" | "trustedAutoRun";
  enabled: boolean;
  lastRunAtMs: number | null;
  lastRunSummary: string | null;
  lastRunError: string | null;
};

export type SettingsSkillUpsertInput = {
  skillId?: string;
  slug: string;
  title: string;
  description: string;
  instructionsMarkdown: string;
  runtimeKind: "none" | "python3" | "node" | "bash";
  scriptContent?: string | null;
  requiredSecrets?: string[];
  trustMode?: "requireApproval" | "trustedAutoRun";
  enabled: boolean;
};

export type SettingsSkillRunResult = {
  succeeded: boolean;
  exitCode: number;
  stdout: string;
  stderr: string;
  durationMs: number;
  error: string | null;
};

export type SettingsSecretItem = {
  name: string;
  description: string | null;
  createdAtMs: number;
  updatedAtMs: number;
};

export type SettingsSecretUpsertInput = {
  name: string;
  value: string;
  description?: string | null;
};

export type SettingsRoutineItem = {
  id: string;
  name: string;
  actionKind: "dailyBriefing" | "agentPrompt" | "skill";
  prompt: string | null;
  skillId?: string | null;
  skillArgumentsJson?: string | null;
  scheduleKind: "daily" | "weekdays" | "weekly" | "intervalMinutes";
  hourOfDay: number;
  minuteOfHour: number;
  dayOfWeek: number | null;
  intervalMinutes: number | null;
  enabled: boolean;
  nextRunAtMs: number | null;
  lastRunAtMs: number | null;
  lastSummary: string | null;
  lastError: string | null;
};

export type SettingsRoutineUpsertInput = {
  routineId?: string;
  name: string;
  actionKind: "dailyBriefing" | "agentPrompt" | "skill";
  scheduleKind: "daily" | "weekdays" | "weekly" | "intervalMinutes";
  prompt?: string | null;
  skillId?: string | null;
  skillSlug?: string | null;
  skillArgumentsJson?: string | null;
  hourOfDay: number;
  minuteOfHour: number;
  dayOfWeek?: number | null;
  intervalMinutes?: number | null;
  enabled: boolean;
};

export type SettingsMemoryItem = {
  memoryId: string;
  key: string;
  value: string;
  sensitive: boolean;
};

export type SettingsProjectProfileItem = {
  id: string;
  name: string;
  rootPath: string;
  description: string | null;
  allowWriteFiles: boolean;
  allowRunCommands: boolean;
  allowNetwork: boolean;
  isDefault: boolean;
};

export type SettingsProjectProfileUpsertInput = {
  profileId?: string;
  name: string;
  rootPath: string;
  description?: string | null;
  allowWriteFiles: boolean;
  allowRunCommands: boolean;
  allowNetwork: boolean;
  isDefault: boolean;
};

export type SettingsShortcutStatus = {
  config: {
    schemaVersion: 1;
    enabled: boolean;
    toggleWindow: string;
    captureScreen: string;
    pasteClipboard: string;
    updatedAt: string;
  };
  registered: {
    toggleWindow: boolean;
    captureScreen: boolean;
    pasteClipboard: boolean;
  };
  screenPermission: string;
};

export type SettingsShortcutUpdateInput = {
  enabled: boolean;
  toggleWindow: string;
  captureScreen: string;
  pasteClipboard: string;
};

export type SettingsMcpServer = {
  id: string;
  name: string;
  transport: "stdio" | "http";
  enabled: boolean;
  command: string | null;
  args: string[];
  envKeys: string[];
  endpointUrl: string | null;
  headerKeys: string[];
  toolPolicy: "readOnlyAutoApprove" | "allowAll" | "disabled";
  timeoutSeconds: number;
};

export type SettingsMcpUpsertInput = {
  serverId?: string;
  name: string;
  transport: "stdio" | "http";
  enabled: boolean;
  command?: string | null;
  args?: string[];
  env?: Record<string, string> | null;
  endpointUrl?: string | null;
  headers?: Record<string, string> | null;
  toolPolicy: "readOnlyAutoApprove" | "allowAll" | "disabled";
  timeoutSeconds: number;
};

export type SettingsMcpTestResult = {
  succeeded: boolean;
  serverName: string | null;
  protocolVersion: string | null;
  tools: Array<{ name: string; description: string | null; isReadOnly: boolean }>;
  error: string | null;
};

export type SettingsEmailAccount = {
  provider: "outlook" | "gmail";
  connected: boolean;
  oauthReady: boolean;
  displayAddress: string | null;
  detail: string | null;
};

export type SettingsEmailMonitor = {
  enabled: boolean;
  intervalMinutes: number;
  maxEmailsPerCheck: number;
  useAiClassification: boolean;
  autoMarkReadOnList: boolean;
  vipSenders: string[];
  importantKeywords: string[];
  lastCheckedAtMs: number | null;
  lastSummary: string | null;
  lastError: string | null;
  connectedAccountCount: number;
};

export type SettingsConversationSummary = {
  id: string;
  title: string;
  messageCount: number;
};

export type SettingsViewProps = Readonly<{
  activeTab: SettingsTab;
  onTabChange: (tab: SettingsTab) => void;
  onClose: () => void;

  themePreference: ThemePreference;
  resolvedTheme: "dark" | "light";
  onThemePreferenceChange: (next: ThemePreference) => void;

  shortcutStatus?: SettingsShortcutStatus;
  shortcutBusy?: boolean;
  shortcutNotice?: string;
  onRefreshShortcuts?: () => void;
  onSaveShortcuts?: (input: SettingsShortcutUpdateInput) => Promise<boolean> | void;
  onOpenScreenRecordingSettings?: () => void;

  emailAccounts: readonly SettingsEmailAccount[];
  emailBusyProvider?: "outlook" | "gmail";
  emailNotice?: string;
  emailMonitor?: SettingsEmailMonitor;
  monitorBusy: boolean;
  monitorNotice?: string;
  vipInput: string;
  keywordInput: string;
  onVipInputChange: (value: string) => void;
  onKeywordInputChange: (value: string) => void;
  onRefreshEmailAccounts: () => void;
  onConnectEmailAccount: (provider: "outlook" | "gmail") => void;
  onDisconnectEmailAccount: (provider: "outlook" | "gmail") => void;
  onSaveEmailMonitorSettings: (patch: Partial<SettingsEmailMonitor>) => void;
  onRunEmailMonitorNow: () => void;

  mcpServers?: readonly SettingsMcpServer[];
  mcpBusy?: boolean;
  mcpNotice?: string;
  mcpTestResults?: Readonly<Record<string, SettingsMcpTestResult>>;
  onRefreshMcpServers?: () => void;
  onSaveMcpServer?: (input: SettingsMcpUpsertInput) => Promise<boolean> | void;
  onDeleteMcpServer?: (serverId: string) => void;
  onTestMcpServer?: (serverId: string) => void;

  skills?: readonly SettingsSkillItem[];
  skillsBusy?: boolean;
  skillsNotice?: string;
  skillRunResults?: Readonly<Record<string, SettingsSkillRunResult>>;
  secrets?: readonly SettingsSecretItem[];
  secretsBusy?: boolean;
  secretsNotice?: string;
  onRefreshSkills?: () => void;
  onSaveSkill?: (input: SettingsSkillUpsertInput) => Promise<boolean> | void;
  onDeleteSkill?: (skillId: string) => void;
  onRunSkill?: (skillId: string) => void;
  onRefreshSecrets?: () => void;
  onSaveSecret?: (input: SettingsSecretUpsertInput) => Promise<boolean> | void;
  onDeleteSecret?: (name: string) => void;

  routines?: readonly SettingsRoutineItem[];
  routinesBusy?: boolean;
  routinesNotice?: string;
  onRefreshRoutines?: () => void;
  onSaveRoutine?: (input: SettingsRoutineUpsertInput) => Promise<boolean> | void;
  onDeleteRoutine?: (routineId: string) => void;
  onRunRoutineNow?: (routineId: string) => void;

  memoryFacts?: readonly SettingsMemoryItem[];
  memoryBusy?: boolean;
  memoryQuery?: string;
  onMemoryQueryChange?: (query: string) => void;
  onRefreshMemoryFacts?: (query?: string) => void;
  onRetractMemoryFact?: (memoryId: string) => void;

  knowledgeStatus?: SettingsKnowledgeStatus | null;
  knowledgeDocuments?: readonly SettingsKnowledgeDocument[];
  knowledgeFolders?: readonly SettingsKnowledgeFolder[];
  knowledgeSearchHits?: readonly SettingsKnowledgeSearchHit[];
  knowledgeSearchMode?: string | null;
  knowledgeBusy?: boolean;
  knowledgeNotice?: string;
  onRefreshKnowledge?: () => void;
  onReindexKnowledge?: () => void;
  onSearchKnowledge?: (query: string, sourceKind?: string | null) => Promise<void> | void;
  onSaveKnowledgeNote?: (input: SettingsKnowledgeNoteUpsertInput) => Promise<boolean> | void;
  onUploadKnowledgeDocument?: (input: SettingsKnowledgeUploadInput) => Promise<boolean> | void;
  onDeleteKnowledgeDocument?: (documentId: string) => void;
  onSaveKnowledgeFolder?: (input: SettingsKnowledgeFolderUpsertInput) => Promise<boolean> | void;
  onDeleteKnowledgeFolder?: (sourceId: string) => void;
  onSyncKnowledgeFolder?: (sourceId: string) => void;
  onPickKnowledgeFolderPath?: () => Promise<string | undefined>;

  projectProfiles?: readonly SettingsProjectProfileItem[];
  projectProfilesBusy?: boolean;
  projectProfilesNotice?: string;
  onRefreshProjectProfiles?: () => void;
  onSaveProjectProfile?: (input: SettingsProjectProfileUpsertInput) => Promise<boolean> | void;
  onDeleteProjectProfile?: (profileId: string) => void;
  onApplyProjectProfile?: (profile: SettingsProjectProfileItem) => void;

  workspaceRoot?: string;
  allowWriteFiles: boolean;
  allowRunCommands: boolean;
  canSelectWorkspaceDirectory: boolean;
  onSelectWorkspaceDirectory: () => void;
  onClearWorkspaceDirectory: () => void;
  onAllowWriteFilesChange: (checked: boolean) => void;
  onAllowRunCommandsChange: (checked: boolean) => void;

  status: DesktopRealtimeStatus;
  wakeState: DesktopRealtimeWakeState;
  wakeLabel: string;
  device?: DesktopDevice;
  conversation?: SettingsConversationSummary;
  recentConversations: readonly SettingsConversationSummary[];
  onConnectVoice: () => void;
  onDisconnectVoice: () => void;
  voiceAutoScreen?: boolean;
  onVoiceAutoScreenChange?: (enabled: boolean) => void;
  onCreateConversation: () => void;
  onSelectConversation: (conversationId: string) => void;

  backendConnectionState: string;
  diagnostics?: DesktopDiagnostics;
  diagnosticsActionState?: DesktopActionState;
  onLoadDiagnostics: () => void;
  mobilePairing?: MobilePairing;
  creatingMobilePairing: boolean;
  mobilePairingActionState?: DesktopActionState;
  onCreateMobilePairing: () => void;
  version: string;
}>;

function parseKeyValueLines(value: string): Record<string, string> {
  const result: Record<string, string> = {};
  for (const rawLine of value.split("\n")) {
    const line = rawLine.trim();
    if (!line) {
      continue;
    }
    const eqIndex = line.indexOf("=");
    if (eqIndex <= 0) {
      continue;
    }
    const key = line.slice(0, eqIndex).trim();
    const val = line.slice(eqIndex + 1).trim();
    if (key.length > 0) {
      result[key] = val;
    }
  }
  return result;
}

function parseRuleList(value: string): string[] {
  return value
    .split(/[,，\n]/)
    .map(item => item.trim())
    .filter(item => item.length > 0);
}

function realtimeStatusText(status: DesktopRealtimeStatus): string {
  switch (status) {
    case "connected": return "语音在线";
    case "connecting": return "正在连接";
    case "degraded": return "连接异常";
    default: return "未连接";
  }
}

const settingsMenuItems: ReadonlyArray<{
  key: SettingsTab;
  label: string;
  icon: typeof Mail;
}> = [
  { key: "email", label: "邮箱与巡检", icon: Mail },
  { key: "mcp", label: "MCP 工具", icon: Plug },
  { key: "skills", label: "技能与密钥", icon: Sparkles },
  { key: "routines", label: "定时简报", icon: Clock },
  { key: "memory", label: "长期记忆", icon: Brain },
  { key: "knowledge", label: "知识库", icon: BookOpen },
  { key: "workspace", label: "工作区与权限", icon: FolderOpen },
  { key: "appearance", label: "外观与快捷键", icon: Palette },
  { key: "voice", label: "语音与上下文", icon: Mic },
  { key: "system", label: "系统诊断与配对", icon: Activity }
];

export function SettingsView(props: SettingsViewProps) {
  const {
    activeTab,
    onTabChange,
    onClose,
    themePreference,
    resolvedTheme,
    onThemePreferenceChange,
    shortcutStatus,
    shortcutBusy = false,
    shortcutNotice,
    onRefreshShortcuts,
    onSaveShortcuts,
    onOpenScreenRecordingSettings,
    emailAccounts,
    emailBusyProvider,
    emailNotice,
    emailMonitor,
    monitorBusy,
    monitorNotice,
    vipInput,
    keywordInput,
    onVipInputChange,
    onKeywordInputChange,
    onRefreshEmailAccounts,
    onConnectEmailAccount,
    onDisconnectEmailAccount,
    onSaveEmailMonitorSettings,
    onRunEmailMonitorNow,
    mcpServers = [],
    mcpBusy = false,
    mcpNotice,
    mcpTestResults = {},
    onRefreshMcpServers,
    onSaveMcpServer,
    onDeleteMcpServer,
    onTestMcpServer,
    skills = [],
    skillsBusy = false,
    skillsNotice,
    skillRunResults = {},
    secrets = [],
    secretsBusy = false,
    secretsNotice,
    onRefreshSkills,
    onSaveSkill,
    onDeleteSkill,
    onRunSkill,
    onRefreshSecrets,
    onSaveSecret,
    onDeleteSecret,
    routines = [],
    routinesBusy = false,
    routinesNotice,
    onRefreshRoutines,
    onSaveRoutine,
    onDeleteRoutine,
    onRunRoutineNow,
    memoryFacts = [],
    memoryBusy = false,
    memoryQuery = "",
    onMemoryQueryChange,
    onRefreshMemoryFacts,
    onRetractMemoryFact,
    knowledgeStatus = null,
    knowledgeDocuments = [],
    knowledgeFolders = [],
    knowledgeSearchHits = [],
    knowledgeSearchMode = null,
    knowledgeBusy = false,
    knowledgeNotice,
    onRefreshKnowledge,
    onReindexKnowledge,
    onSearchKnowledge,
    onSaveKnowledgeNote,
    onUploadKnowledgeDocument,
    onDeleteKnowledgeDocument,
    onSaveKnowledgeFolder,
    onDeleteKnowledgeFolder,
    onSyncKnowledgeFolder,
    onPickKnowledgeFolderPath,
    projectProfiles = [],
    projectProfilesBusy = false,
    projectProfilesNotice,
    onRefreshProjectProfiles,
    onSaveProjectProfile,
    onDeleteProjectProfile,
    onApplyProjectProfile,
    workspaceRoot,
    allowWriteFiles,
    allowRunCommands,
    canSelectWorkspaceDirectory,
    onSelectWorkspaceDirectory,
    onClearWorkspaceDirectory,
    onAllowWriteFilesChange,
    onAllowRunCommandsChange,
    status,
    wakeState,
    wakeLabel,
    device,
    conversation,
    recentConversations,
    onConnectVoice,
    onDisconnectVoice,
    voiceAutoScreen = true,
    onVoiceAutoScreenChange,
    onCreateConversation,
    onSelectConversation,
    backendConnectionState,
    diagnostics,
    diagnosticsActionState,
    onLoadDiagnostics,
    mobilePairing,
    creatingMobilePairing,
    mobilePairingActionState,
    onCreateMobilePairing,
    version
  } = props;

  return (
    <section className="settings-view" aria-label="设置中心">
      <header className="settings-header">
        <div className="settings-header-title">
          <Title level={3} style={{ margin: 0 }}>设置</Title>
          <Text type="secondary">
            统一管理外观、邮箱巡检、工作区权限与系统诊断
          </Text>
        </div>
        <Button icon={<ArrowLeft size={15} />} onClick={onClose}>
          返回工作台
        </Button>
      </header>

      <div className="settings-body">
        <aside className="settings-sidebar" aria-label="设置分类">
          <div className="settings-menu" role="tablist" aria-orientation="vertical">
            {settingsMenuItems.map(item => {
              const IconComp = item.icon;
              const active = activeTab === item.key;
              return (
                <button
                  key={item.key}
                  type="button"
                  role="tab"
                  aria-selected={active}
                  className={`settings-menu-item ${active ? "is-active" : ""}`}
                  onClick={() => onTabChange(item.key)}
                >
                  <IconComp size={15} />
                  <span>{item.label}</span>
                </button>
              );
            })}
          </div>
        </aside>

        <div className="settings-scroll">
          <div className="settings-content">
            {activeTab === "email" ? (
              <>
                <Card
                  className="settings-card"
                  title="邮箱接入"
                  extra={
                    <Button size="small" icon={<RefreshCw size={13} />} onClick={onRefreshEmailAccounts}>
                      刷新状态
                    </Button>
                  }
                >
                  {emailAccounts.length > 0 ? (
                    <div className="settings-list">
                      {emailAccounts.map(account => {
                        const label = account.provider === "outlook" ? "Outlook" : "Gmail";
                        const busy = emailBusyProvider === account.provider;
                        const needsReconnect = !account.connected && Boolean(account.displayAddress);
                        return (
                          <div key={account.provider} className="settings-row">
                            <div className="settings-row-info">
                              <Space size={8} align="center">
                                <Text strong>{label}</Text>
                                <Tag color={account.connected ? "success" : needsReconnect || !account.oauthReady ? "warning" : "default"}>
                                  {account.connected
                                    ? "已连接"
                                    : needsReconnect
                                      ? "需重新授权"
                                      : account.oauthReady
                                        ? "未接入"
                                        : "待配置 OAuth"}
                                </Tag>
                              </Space>
                              <Text type="secondary">
                                {account.connected
                                  ? account.displayAddress ?? `${label} 已授权`
                                  : needsReconnect
                                    ? `${account.displayAddress}：${account.detail ?? "凭据需要重新授权，请点击右侧按钮重新连接。"}`
                                    : account.oauthReady
                                      ? account.detail ?? "点击右侧按钮在浏览器完成一键 OAuth 授权"
                                      : "请先在后端配置应用级 ClientId 后重启后端"}
                              </Text>
                            </div>
                            {account.connected ? (
                              <Button
                                danger
                                ghost
                                loading={busy}
                                onClick={() => onDisconnectEmailAccount(account.provider)}
                              >
                                {busy ? "处理中…" : "断开连接"}
                              </Button>
                            ) : (
                              <Button
                                type="primary"
                                loading={busy}
                                onClick={() => onConnectEmailAccount(account.provider)}
                              >
                                {busy ? "打开中…" : needsReconnect ? `重新连接 ${label}` : `连接 ${label}`}
                              </Button>
                            )}
                          </div>
                        );
                      })}
                    </div>
                  ) : (
                    <Text type="secondary">
                      后端暂未返回邮箱提供商配置，请确认后端服务已连接并支持邮箱 OAuth。
                    </Text>
                  )}

                  {emailNotice ? (
                    <Alert style={{ marginTop: 14 }} type="info" showIcon title={emailNotice} />
                  ) : null}
                </Card>

                <Card
                  className="settings-card"
                  title="重要邮件定时巡检"
                  extra={
                    <Button
                      type="primary"
                      ghost
                      size="small"
                      disabled={!emailMonitor || monitorBusy}
                      loading={monitorBusy}
                      onClick={onRunEmailMonitorNow}
                    >
                      {monitorBusy ? "巡检中…" : "立即巡检"}
                    </Button>
                  }
                >
                  {emailMonitor ? (
                    <div className="settings-list">
                      <div className="settings-row">
                        <div className="settings-row-info">
                          <Text strong>启用定时巡检</Text>
                          <Text type="secondary">开启后将按设定周期自动扫描未读邮件并推送提醒</Text>
                        </div>
                        <Switch
                          checked={emailMonitor.enabled}
                          disabled={monitorBusy}
                          onChange={checked => onSaveEmailMonitorSettings({ enabled: checked })}
                        />
                      </div>

                      <div className="settings-row">
                        <div className="settings-row-info">
                          <Text strong>巡检频率</Text>
                          <Text type="secondary">两次后台巡检之间的间隔时间</Text>
                        </div>
                        <Select
                          style={{ width: 150 }}
                          value={emailMonitor.intervalMinutes}
                          disabled={monitorBusy || !emailMonitor.enabled}
                          onChange={value => onSaveEmailMonitorSettings({ intervalMinutes: value })}
                          options={[
                            { value: 5, label: "每 5 分钟" },
                            { value: 10, label: "每 10 分钟" },
                            { value: 15, label: "每 15 分钟" },
                            { value: 30, label: "每 30 分钟" },
                            { value: 60, label: "每 60 分钟" }
                          ]}
                        />
                      </div>

                      <div className="settings-row">
                        <div className="settings-row-info">
                          <Text strong>AI 重要度识别</Text>
                          <Text type="secondary">结合语义上下文判断邮件紧急程度</Text>
                        </div>
                        <Switch
                          checked={emailMonitor.useAiClassification}
                          disabled={monitorBusy}
                          onChange={checked => onSaveEmailMonitorSettings({ useAiClassification: checked })}
                        />
                      </div>

                      <div className="settings-row">
                        <div className="settings-row-info">
                          <Text strong>查信后自动标为已读</Text>
                          <Text type="secondary">
                            聊天列出未读汇总后，自动把已展示邮件在原邮箱标为已读（不包含被过滤的推广/社交邮件；后台巡检不会自动标已读）
                          </Text>
                        </div>
                        <Switch
                          checked={emailMonitor.autoMarkReadOnList}
                          disabled={monitorBusy}
                          onChange={checked => onSaveEmailMonitorSettings({ autoMarkReadOnList: checked })}
                        />
                      </div>

                      {emailMonitor.lastSummary ? (
                        <Text type="secondary">
                          最近巡检：
                          {emailMonitor.lastCheckedAtMs
                            ? `${new Date(emailMonitor.lastCheckedAtMs).toLocaleTimeString("zh-CN", { hour12: false })} · `
                            : ""}
                          {emailMonitor.lastSummary}
                        </Text>
                      ) : null}

                      {emailMonitor.lastError ? (
                        <Alert type="error" showIcon title={emailMonitor.lastError} />
                      ) : null}

                      {monitorNotice ? (
                        <Alert type="info" showIcon title={monitorNotice} />
                      ) : null}

                      <Divider style={{ margin: "6px 0" }} />

                      <div className="settings-field-group">
                        <Text strong>VIP 发件人（逗号分隔，命中直接紧急提醒）</Text>
                        <Input
                          value={vipInput}
                          onChange={event => onVipInputChange(event.target.value)}
                          placeholder="如 boss@company.com, @client.com"
                        />
                      </div>

                      <div className="settings-field-group">
                        <Text strong>重要关键词（逗号分隔）</Text>
                        <div className="settings-input-submit">
                          <Input
                            value={keywordInput}
                            onChange={event => onKeywordInputChange(event.target.value)}
                            placeholder="如 合同, 发票, 截止, Offer"
                          />
                          <Button
                            type="primary"
                            disabled={monitorBusy}
                            onClick={() => onSaveEmailMonitorSettings({
                              vipSenders: parseRuleList(vipInput),
                              importantKeywords: parseRuleList(keywordInput)
                            })}
                          >
                            保存规则
                          </Button>
                        </div>
                      </div>
                    </div>
                  ) : (
                    <Text type="secondary">暂未获取到定时巡检配置。</Text>
                  )}
                </Card>

                <Card className="settings-card" title="外观主题">
                  <div className="settings-row">
                    <div className="settings-row-info">
                      <Text strong>主题模式</Text>
                      <Text type="secondary">当前生效：{resolvedTheme === "dark" ? "深色工作台" : "浅色工作台"}</Text>
                    </div>
                    <Segmented
                      value={themePreference}
                      onChange={value => onThemePreferenceChange(value as ThemePreference)}
                      options={[
                        { label: "浅色", value: "light" },
                        { label: "深色", value: "dark" },
                        { label: "跟随系统", value: "system" }
                      ]}
                    />
                  </div>
                </Card>
              </>
            ) : null}

            {activeTab === "mcp" ? (
              <McpSettingsSection
                servers={mcpServers}
                busy={mcpBusy}
                notice={mcpNotice}
                testResults={mcpTestResults}
                onRefresh={onRefreshMcpServers}
                onSave={onSaveMcpServer}
                onDelete={onDeleteMcpServer}
                onTest={onTestMcpServer}
              />
            ) : null}

            {activeTab === "skills" ? (
              <SkillsAndSecretsSettingsSection
                skills={skills}
                skillsBusy={skillsBusy}
                skillsNotice={skillsNotice}
                skillRunResults={skillRunResults}
                secrets={secrets}
                secretsBusy={secretsBusy}
                secretsNotice={secretsNotice}
                onRefreshSkills={onRefreshSkills}
                onSaveSkill={onSaveSkill}
                onDeleteSkill={onDeleteSkill}
                onRunSkill={onRunSkill}
                onRefreshSecrets={onRefreshSecrets}
                onSaveSecret={onSaveSecret}
                onDeleteSecret={onDeleteSecret}
              />
            ) : null}

            {activeTab === "routines" ? (
              <RoutinesSettingsSection
                routines={routines}
                skills={skills}
                busy={routinesBusy}
                notice={routinesNotice}
                onRefresh={onRefreshRoutines}
                onSave={onSaveRoutine}
                onDelete={onDeleteRoutine}
                onRunNow={onRunRoutineNow}
              />
            ) : null}

            {activeTab === "memory" ? (
              <MemorySettingsSection
                items={memoryFacts}
                busy={memoryBusy}
                query={memoryQuery}
                onQueryChange={onMemoryQueryChange}
                onRefresh={onRefreshMemoryFacts}
                onRetract={onRetractMemoryFact}
              />
            ) : null}

            {activeTab === "knowledge" ? (
              <KnowledgeSettingsSection
                status={knowledgeStatus}
                documents={knowledgeDocuments}
                folders={knowledgeFolders}
                searchHits={knowledgeSearchHits}
                searchMode={knowledgeSearchMode}
                busy={knowledgeBusy}
                notice={knowledgeNotice}
                onRefresh={onRefreshKnowledge}
                onReindex={onReindexKnowledge}
                onSearch={onSearchKnowledge}
                onSaveNote={onSaveKnowledgeNote}
                onUploadDocument={onUploadKnowledgeDocument}
                onDeleteDocument={onDeleteKnowledgeDocument}
                onSaveFolder={onSaveKnowledgeFolder}
                onDeleteFolder={onDeleteKnowledgeFolder}
                onSyncFolder={onSyncKnowledgeFolder}
                onPickFolderPath={onPickKnowledgeFolderPath}
              />
            ) : null}

            {activeTab === "workspace" ? (
              <>
              <Card
                className="settings-card"
                title="本地工作目录与执行权限"
                extra={
                  <Space size={8}>
                    {canSelectWorkspaceDirectory ? (
                      <Button type="primary" icon={<FolderOpen size={14} />} onClick={onSelectWorkspaceDirectory}>
                        {workspaceRoot ? "更换目录" : "选择工作目录"}
                      </Button>
                    ) : null}
                    {workspaceRoot ? (
                      <Button onClick={onClearWorkspaceDirectory}>清除目录</Button>
                    ) : null}
                  </Space>
                }
              >
                <div className="settings-list">
                  <div className="settings-field-group">
                    <Text type="secondary">当前绑定路径</Text>
                    <Text code>{workspaceRoot ?? "尚未选择本地工作目录"}</Text>
                  </div>

                  <Divider style={{ margin: "6px 0" }} />

                  <div className="settings-row">
                    <div className="settings-row-info">
                      <Text strong>允许写入文件（需审批）</Text>
                      <Text type="secondary">
                        {workspaceRoot
                          ? "Agent 修改文件前仍会在右侧行动中心发起人工审批"
                          : "请先选择工作目录后再启用"}
                      </Text>
                    </div>
                    <Switch
                      checked={Boolean(workspaceRoot) && allowWriteFiles}
                      disabled={!workspaceRoot}
                      onChange={onAllowWriteFilesChange}
                    />
                  </div>

                  <div className="settings-row">
                    <div className="settings-row-info">
                      <Text strong>允许执行命令（需审批）</Text>
                      <Text type="secondary">
                        {workspaceRoot
                          ? "Agent 运行终端命令前需要你明确批准"
                          : "请先选择工作目录后再启用"}
                      </Text>
                    </div>
                    <Switch
                      checked={Boolean(workspaceRoot) && allowRunCommands}
                      disabled={!workspaceRoot}
                      onChange={onAllowRunCommandsChange}
                    />
                  </div>
                </div>
              </Card>

              <ProjectProfilesSettingsSection
                profiles={projectProfiles}
                busy={projectProfilesBusy}
                notice={projectProfilesNotice}
                canPickDirectory={canSelectWorkspaceDirectory}
                onPickDirectory={onSelectWorkspaceDirectory}
                onRefresh={onRefreshProjectProfiles}
                onSave={onSaveProjectProfile}
                onDelete={onDeleteProjectProfile}
                onApply={onApplyProjectProfile}
                currentWorkspaceRoot={workspaceRoot}
              />
            </>
            ) : null}

            {activeTab === "appearance" ? (
              <>
                <Card className="settings-card" title="外观与主题">
                  <div className="settings-list">
                    <div className="settings-row">
                      <div className="settings-row-info">
                        <Text strong>界面配色模式</Text>
                        <Text type="secondary">
                          支持深色、浅色一键切换或自动跟随 macOS 系统外观（当前：{resolvedTheme === "dark" ? "深色" : "浅色"}）
                        </Text>
                      </div>
                      <Segmented
                        value={themePreference}
                        onChange={value => onThemePreferenceChange(value as ThemePreference)}
                        options={[
                          { label: "浅色", value: "light" },
                          { label: "深色", value: "dark" },
                          { label: "跟随系统", value: "system" }
                        ]}
                      />
                    </div>
                  </div>
                </Card>

                <ShortcutSettingsSection
                  status={shortcutStatus}
                  busy={shortcutBusy}
                  notice={shortcutNotice}
                  onRefresh={onRefreshShortcuts}
                  onSave={onSaveShortcuts}
                  onOpenScreenSettings={onOpenScreenRecordingSettings}
                />
              </>
            ) : null}

            {activeTab === "voice" ? (
              <>
                <Card
                  className="settings-card"
                  title="Realtime 语音与本地唤醒"
                  extra={
                    <Button
                      type={status === "connected" ? "default" : "primary"}
                      danger={status === "connected"}
                      loading={status === "connecting"}
                      onClick={status === "connected" ? onDisconnectVoice : onConnectVoice}
                    >
                      {status === "connected" ? "断开语音" : status === "connecting" ? "正在连接…" : "连接语音"}
                    </Button>
                  }
                >
                  <div className="settings-list">
                    <div className="settings-row">
                      <Text type="secondary">Realtime 状态</Text>
                      <Tag color={status === "connected" ? "success" : status === "degraded" ? "error" : "default"}>
                        {realtimeStatusText(status)}
                      </Tag>
                    </div>
                    <div className="settings-row">
                      <Text type="secondary">本地唤醒词状态</Text>
                      <Tag color={wakeState === "awake" ? "success" : wakeState === "error" ? "error" : "default"}>
                        {wakeLabel}
                      </Tag>
                    </div>
                    {onVoiceAutoScreenChange ? (
                      <div className="settings-row">
                        <div className="settings-row-info">
                          <Text strong>语音自动联动截屏</Text>
                          <Text type="secondary">
                            语音说出「看看我屏幕上的报错」等指令时自动截取当前屏幕并附带给 Agent
                          </Text>
                        </div>
                        <Switch checked={voiceAutoScreen} onChange={onVoiceAutoScreenChange} />
                      </div>
                    ) : null}
                    {device ? (
                      <div className="settings-row">
                        <Text type="secondary">音频设备</Text>
                        <Text>{desktopDeviceAudioLabel(device)}</Text>
                      </div>
                    ) : null}
                  </div>
                </Card>

                <Card
                  className="settings-card"
                  title="常驻上下文管理"
                  extra={
                    <Button icon={<Plus size={14} />} onClick={onCreateConversation}>
                      新建上下文
                    </Button>
                  }
                >
                  <Text type="secondary" style={{ display: "block", marginBottom: 12 }}>
                    当前上下文：{conversation?.title ?? "默认常驻中枢"}
                  </Text>
                  {recentConversations.length > 0 ? (
                    <div className="settings-list">
                      {recentConversations.slice(0, 8).map(item => (
                        <div key={item.id} className="settings-row">
                          <Text ellipsis style={{ maxWidth: 420 }}>{item.title}</Text>
                          <Space size={10}>
                            <Text type="secondary">{item.messageCount} 条记录</Text>
                            <Button
                              size="small"
                              type={conversation?.id === item.id ? "primary" : "default"}
                              onClick={() => onSelectConversation(item.id)}
                            >
                              {conversation?.id === item.id ? "当前" : "切换"}
                            </Button>
                          </Space>
                        </div>
                      ))}
                    </div>
                  ) : (
                    <Text type="secondary">暂无历史上下文归档。</Text>
                  )}
                </Card>
              </>
            ) : null}

            {activeTab === "system" ? (
              <>
                <Card
                  className="settings-card"
                  title={`系统状态与运行诊断（Desktop ${version}）`}
                  extra={
                    <Button
                      icon={<Activity size={14} />}
                      loading={diagnosticsActionState?.status === "pending"}
                      disabled={diagnosticsActionState?.status === "terminal"}
                      onClick={onLoadDiagnostics}
                    >
                      {diagnosticsActionState?.status === "pending" ? "诊断中…" : "运行诊断"}
                    </Button>
                  }
                >
                  <div className="settings-list">
                    <div className="settings-row">
                      <Text type="secondary">Backend 连接</Text>
                      <Tag color={backendConnectionState === "connected" ? "success" : "error"}>
                        {backendConnectionState}
                      </Tag>
                    </div>
                    <div className="settings-row">
                      <Text type="secondary">Desktop 设备</Text>
                      <Text>{device ? desktopDeviceStatusLabel(device) : "未加载"}</Text>
                    </div>
                  </div>
                  {diagnostics ? (
                    <Descriptions
                      size="small"
                      column={3}
                      style={{ marginTop: 16 }}
                      items={[
                        { key: "backend", label: "Backend", children: diagnostics.version },
                        { key: "db", label: "Database", children: diagnostics.databaseAvailable ? "正常" : "不可用" },
                        { key: "uptime", label: "Uptime", children: `${diagnostics.uptimeSeconds}s` },
                        { key: "outbox", label: "Outbox", children: diagnostics.pendingOutbox },
                        { key: "devices", label: "Devices", children: diagnostics.onlineDevices }
                      ]}
                    />
                  ) : null}
                </Card>

                <Card
                  className="settings-card"
                  title="移动端配对"
                  extra={
                    <Button
                      type="primary"
                      icon={<Smartphone size={14} />}
                      loading={creatingMobilePairing || mobilePairingActionState?.status === "pending"}
                      disabled={mobilePairingActionState?.status === "terminal"}
                      onClick={onCreateMobilePairing}
                    >
                      生成配对码
                    </Button>
                  }
                >
                  <Text type="secondary" style={{ display: "block" }}>
                    生成一次性配对码，用于连接你的移动设备。
                  </Text>
                  {mobilePairing ? (
                    <Space size={12} align="baseline" style={{ marginTop: 12 }}>
                      <Text code style={{ fontSize: 18 }}>{mobilePairing.code}</Text>
                      <Text type="secondary">{new Date(mobilePairing.expiresAtMs).toLocaleTimeString()} 前有效</Text>
                    </Space>
                  ) : null}
                </Card>
              </>
            ) : null}
          </div>
        </div>
      </div>
    </section>
  );
}

function SkillsAndSecretsSettingsSection(props: {
  skills: readonly SettingsSkillItem[];
  skillsBusy: boolean;
  skillsNotice?: string;
  skillRunResults: Readonly<Record<string, SettingsSkillRunResult>>;
  secrets: readonly SettingsSecretItem[];
  secretsBusy: boolean;
  secretsNotice?: string;
  onRefreshSkills?: () => void;
  onSaveSkill?: (input: SettingsSkillUpsertInput) => Promise<boolean> | void;
  onDeleteSkill?: (skillId: string) => void;
  onRunSkill?: (skillId: string) => void;
  onRefreshSecrets?: () => void;
  onSaveSecret?: (input: SettingsSecretUpsertInput) => Promise<boolean> | void;
  onDeleteSecret?: (name: string) => void;
}) {
  const {
    skills,
    skillsBusy,
    skillsNotice,
    skillRunResults,
    secrets,
    secretsBusy,
    secretsNotice,
    onRefreshSkills,
    onSaveSkill,
    onDeleteSkill,
    onRunSkill,
    onRefreshSecrets,
    onSaveSecret,
    onDeleteSecret
  } = props;

  const [editingSkillId, setEditingSkillId] = useState<string | undefined>();
  const [slug, setSlug] = useState("");
  const [title, setTitle] = useState("");
  const [description, setDescription] = useState("");
  const [instructionsMarkdown, setInstructionsMarkdown] = useState("");
  const [runtimeKind, setRuntimeKind] = useState<"none" | "python3" | "node" | "bash">("python3");
  const [scriptContent, setScriptContent] = useState("");
  const [requiredSecretsText, setRequiredSecretsText] = useState("");
  const [trustMode, setTrustMode] = useState<"requireApproval" | "trustedAutoRun">("requireApproval");
  const [enabled, setEnabled] = useState(true);
  const [expandedSkillIds, setExpandedSkillIds] = useState<ReadonlySet<string>>(() => new Set());

  const [secretName, setSecretName] = useState("");
  const [secretValue, setSecretValue] = useState("");
  const [secretDesc, setSecretDesc] = useState("");

  function resetSkillForm(): void {
    setEditingSkillId(undefined);
    setSlug("");
    setTitle("");
    setDescription("");
    setInstructionsMarkdown("");
    setRuntimeKind("python3");
    setScriptContent("");
    setRequiredSecretsText("");
    setTrustMode("requireApproval");
    setEnabled(true);
  }

  function startEditSkill(skill: SettingsSkillItem): void {
    setEditingSkillId(skill.id);
    setSlug(skill.slug);
    setTitle(skill.title);
    setDescription(skill.description);
    setInstructionsMarkdown(skill.instructionsMarkdown);
    setRuntimeKind(skill.runtimeKind);
    setScriptContent(skill.scriptContent ?? "");
    setRequiredSecretsText(skill.requiredSecrets.join(", "));
    setTrustMode(skill.trustMode);
    setEnabled(skill.enabled);
  }

  async function handleSaveSkill(): Promise<void> {
    if (!onSaveSkill || !slug.trim() || !title.trim()) {
      return;
    }
    const requiredSecrets = requiredSecretsText
      .split(/[,\s]+/)
      .map(s => s.trim())
      .filter(Boolean);
    const ok = await onSaveSkill({
      skillId: editingSkillId,
      slug: slug.trim().toLowerCase(),
      title: title.trim(),
      description: description.trim(),
      instructionsMarkdown: instructionsMarkdown.trim(),
      runtimeKind,
      scriptContent: runtimeKind === "none" ? null : scriptContent,
      requiredSecrets,
      trustMode,
      enabled
    });
    if (ok !== false) {
      resetSkillForm();
    }
  }

  async function handleSaveSecret(): Promise<void> {
    if (!onSaveSecret || !secretName.trim() || !secretValue.trim()) {
      return;
    }
    const ok = await onSaveSecret({
      name: secretName.trim().toUpperCase(),
      value: secretValue,
      description: secretDesc.trim() || null
    });
    if (ok !== false) {
      setSecretName("");
      setSecretValue("");
      setSecretDesc("");
    }
  }

  return (
    <>
      <Card
        className="settings-card"
        title={`自建技能库（${skills.length} 个）`}
        extra={
          <Button size="small" icon={<RefreshCw size={13} />} onClick={onRefreshSkills} loading={skillsBusy}>
            刷新
          </Button>
        }
      >
        {skills.length > 0 ? (
          <div className="settings-list">
            {skills.map(skill => {
              const runResult = skillRunResults[skill.id];
              const expanded = expandedSkillIds.has(skill.id);
              return (
                <div key={skill.id} className="settings-row" style={{ flexDirection: "column", alignItems: "stretch", gap: 8 }}>
                  <div style={{ display: "flex", justifyContent: "space-between", alignItems: "flex-start", gap: 12 }}>
                    <div className="settings-row-info" style={{ flex: 1 }}>
                      <Space size={8} wrap>
                        <Text strong>{skill.title}</Text>
                        <Tag>{skill.slug}</Tag>
                        <Tag color="blue">{skill.runtimeKind}</Tag>
                        <Tag color={skill.trustMode === "trustedAutoRun" ? "success" : "warning"}>
                          {skill.trustMode === "trustedAutoRun" ? "已信任自动运行" : "需审批"}
                        </Tag>
                        {!skill.enabled ? <Tag color="default">已停用</Tag> : null}
                      </Space>
                      {skill.description ? (
                        <Text type="secondary" style={{ display: "block", marginTop: 4 }}>{skill.description}</Text>
                      ) : null}
                      {skill.requiredSecrets.length > 0 ? (
                        <Text type="secondary" style={{ display: "block", fontSize: 12, marginTop: 2 }}>
                          依赖密钥：{skill.requiredSecrets.join(", ")}
                        </Text>
                      ) : null}
                    </div>
                    <Space size={6} wrap>
                      {skill.runtimeKind !== "none" ? (
                        <Button size="small" icon={<Play size={13} />} loading={skillsBusy} onClick={() => onRunSkill?.(skill.id)}>
                          试运行
                        </Button>
                      ) : null}
                      <Button
                        size="small"
                        onClick={() => void onSaveSkill?.({
                          skillId: skill.id,
                          slug: skill.slug,
                          title: skill.title,
                          description: skill.description,
                          instructionsMarkdown: skill.instructionsMarkdown,
                          runtimeKind: skill.runtimeKind,
                          scriptContent: skill.scriptContent,
                          requiredSecrets: skill.requiredSecrets,
                          trustMode: skill.trustMode === "trustedAutoRun" ? "requireApproval" : "trustedAutoRun",
                          enabled: skill.enabled
                        })}
                      >
                        {skill.trustMode === "trustedAutoRun" ? "撤销信任" : "设为信任"}
                      </Button>
                      <Button
                        size="small"
                        onClick={() => {
                          setExpandedSkillIds(prev => {
                            const next = new Set(prev);
                            if (next.has(skill.id)) {
                              next.delete(skill.id);
                            } else {
                              next.add(skill.id);
                            }
                            return next;
                          });
                        }}
                      >
                        {expanded ? "收起代码" : "查看代码"}
                      </Button>
                      <Button size="small" onClick={() => startEditSkill(skill)}>编辑</Button>
                      <Button size="small" danger icon={<Trash2 size={13} />} loading={skillsBusy} onClick={() => onDeleteSkill?.(skill.id)} />
                    </Space>
                  </div>
                  {expanded && (skill.instructionsMarkdown || skill.scriptContent) ? (
                    <pre style={{ margin: 0, padding: 10, borderRadius: 6, fontSize: 12, overflowX: "auto", background: "rgba(128,128,128,0.12)" }}>
                      {skill.instructionsMarkdown ? `# Instructions\n${skill.instructionsMarkdown}\n\n` : ""}
                      {skill.scriptContent ? `# Script (${skill.runtimeKind})\n${skill.scriptContent}` : ""}
                    </pre>
                  ) : null}
                  {runResult ? (
                    <Alert
                      type={runResult.succeeded ? "success" : "error"}
                      showIcon
                      title={`Exit ${runResult.exitCode} · ${runResult.durationMs}ms${runResult.error ? ` · ${runResult.error}` : ""}`}
                      description={
                        <pre style={{ margin: 0, fontSize: 12, whiteSpace: "pre-wrap" }}>
                          {[runResult.stdout, runResult.stderr].filter(Boolean).join("\n") || "(无输出)"}
                        </pre>
                      }
                    />
                  ) : null}
                </div>
              );
            })}
          </div>
        ) : (
          <Text type="secondary">
            暂无已保存的技能。你可以在对话中直接让 Jarvis 创建并保存可复用技能，或在下方手动新建。
          </Text>
        )}
        {skillsNotice ? <Alert style={{ marginTop: 12 }} type="info" showIcon title={skillsNotice} /> : null}
      </Card>

      <Card
        className="settings-card"
        title={editingSkillId ? `编辑技能：${slug}` : "新建技能"}
        extra={editingSkillId ? <Button size="small" onClick={resetSkillForm}>取消编辑</Button> : null}
      >
        {!editingSkillId ? (
          <div style={{ marginBottom: 14 }}>
            <Text type="secondary" style={{ display: "block", marginBottom: 8, fontSize: 12 }}>
              常用效率技能模板（点击预填）：
            </Text>
            <Space wrap size={8}>
              {[
                {
                  slug: "git-standup",
                  title: "Git 日报/周报汇总",
                  description: "汇总指定 Git 仓库最近提交记录生成日报草稿",
                  runtimeKind: "bash" as const,
                  instructionsMarkdown: "传入 {\"repo\": \"/path/to/repo\", \"days\": 7} 或设置工作目录。",
                  scriptContent: "set -e\ngit log --since=\"7 days ago\" --pretty=format:\"- %ad %s (%an)\" --date=short -n 50 || echo \"Not a git repository.\""
                },
                {
                  slug: "folder-audit",
                  title: "目录文件体积与最近改动统计",
                  description: "扫描工作目录的文件数量、大文件与最近修改文件",
                  runtimeKind: "python3" as const,
                  instructionsMarkdown: "设置工作目录或在参数中传入 {\"limit\": 15}。",
                  scriptContent: "import os, json\nargs = json.loads(os.environ.get('JARVIS_SKILL_ARGS') or '{}')\nlimit = int(args.get('limit', 15))\nfiles = []\nfor root, _, names in os.walk('.'):\n    if any(skip in root for skip in ('.git', 'node_modules', 'bin', 'obj')):\n        continue\n    for n in names:\n        p = os.path.join(root, n)\n        try:\n            st = os.stat(p)\n            files.append((st.st_size, st.st_mtime, p))\n        except OSError:\n            pass\nfiles.sort(reverse=True)\nprint(f'Total files scanned: {len(files)}')\nfor size, _, p in files[:limit]:\n    print(f'{size/1024:.1f} KB  {p}')"
                },
                {
                  slug: "http-health-check",
                  title: "接口/网页可用性巡检",
                  description: "定时检查多个 HTTP(S) 服务状态码与响应耗时",
                  runtimeKind: "python3" as const,
                  instructionsMarkdown: "参数格式：{\"urls\": [\"https://example.com\"]}",
                  scriptContent: "import os, json, time, urllib.request\nargs = json.loads(os.environ.get('JARVIS_SKILL_ARGS') or '{}')\nurls = args.get('urls') or ['https://httpbin.org/status/200']\nfor u in urls:\n    t0 = time.time()\n    try:\n        with urllib.request.urlopen(u, timeout=10) as r:\n            print(f'OK {r.status} ({int((time.time()-t0)*1000)}ms) {u}')\n    except Exception as e:\n        print(f'FAIL {u}: {e}')"
                },
                {
                  slug: "log-error-digest",
                  title: "日志错误行聚合",
                  description: "提取最近日志文件中的 ERROR / Exception 并去重计数",
                  runtimeKind: "python3" as const,
                  instructionsMarkdown: "在工作目录运行，统计 .log 文件中的异常行。",
                  scriptContent: "import glob, collections, re\ncounts = collections.Counter()\nfor path in glob.glob('**/*.log', recursive=True)[:20]:\n    try:\n        with open(path, 'r', errors='ignore') as f:\n            for line in f:\n                if re.search(r'(ERROR|Exception|FATAL)', line):\n                    counts[line.strip()[:160]] += 1\n    except OSError:\n        pass\nfor msg, n in counts.most_common(15):\n    print(f'[{n}x] {msg}')\nif not counts:\n    print('No errors found.')"
                }
              ].map(tpl => (
                <Button
                  key={tpl.slug}
                  size="small"
                  onClick={() => {
                    setSlug(tpl.slug);
                    setTitle(tpl.title);
                    setDescription(tpl.description);
                    setRuntimeKind(tpl.runtimeKind);
                    setInstructionsMarkdown(tpl.instructionsMarkdown);
                    setScriptContent(tpl.scriptContent);
                    setTrustMode("requireApproval");
                    setEnabled(true);
                  }}
                >
                  {tpl.title}
                </Button>
              ))}
            </Space>
          </div>
        ) : null}
        <div className="settings-list">
          <div className="settings-row">
            <Text type="secondary">Slug（小写字母/数字/-/_）</Text>
            <Input style={{ width: 280 }} placeholder="例如 invoice-summary" value={slug} onChange={e => setSlug(e.target.value)} />
          </div>
          <div className="settings-row">
            <Text type="secondary">标题</Text>
            <Input style={{ width: 280 }} placeholder="例如 发票 PDF 汇总" value={title} onChange={e => setTitle(e.target.value)} />
          </div>
          <div className="settings-row">
            <Text type="secondary">简述</Text>
            <Input style={{ width: 320 }} placeholder="简述该技能的用途和触发时机" value={description} onChange={e => setDescription(e.target.value)} />
          </div>
          <div className="settings-row">
            <Text type="secondary">脚本运行时</Text>
            <Select
              style={{ width: 220 }}
              value={runtimeKind}
              onChange={setRuntimeKind}
              options={[
                { label: "Python 3", value: "python3" },
                { label: "Node.js", value: "node" },
                { label: "Bash", value: "bash" },
                { label: "仅说明文档 (none)", value: "none" }
              ]}
            />
          </div>
          <div className="settings-row">
            <Text type="secondary">信任策略</Text>
            <Select
              style={{ width: 220 }}
              value={trustMode}
              onChange={setTrustMode}
              options={[
                { label: "每次执行需审批", value: "requireApproval" },
                { label: "已信任（自动执行）", value: "trustedAutoRun" }
              ]}
            />
          </div>
          <div className="settings-row">
            <Text type="secondary">所需密钥名称（逗号分隔）</Text>
            <Input style={{ width: 320 }} placeholder="例如 GITHUB_TOKEN, NOTION_TOKEN" value={requiredSecretsText} onChange={e => setRequiredSecretsText(e.target.value)} />
          </div>
          <div className="settings-row" style={{ alignItems: "flex-start" }}>
            <Text type="secondary">使用说明 (SKILL.md)</Text>
            <Input.TextArea style={{ width: 360 }} rows={3} value={instructionsMarkdown} onChange={e => setInstructionsMarkdown(e.target.value)} />
          </div>
          {runtimeKind !== "none" ? (
            <div className="settings-row" style={{ alignItems: "flex-start" }}>
              <Text type="secondary">脚本代码</Text>
              <Input.TextArea style={{ width: 360, fontFamily: "monospace" }} rows={5} value={scriptContent} onChange={e => setScriptContent(e.target.value)} />
            </div>
          ) : null}
          <div className="settings-row">
            <Text type="secondary">启用</Text>
            <Switch checked={enabled} onChange={setEnabled} />
          </div>
          <div style={{ display: "flex", justifyContent: "flex-end" }}>
            <Button
              type="primary"
              loading={skillsBusy}
              disabled={!slug.trim() || !title.trim() || (runtimeKind !== "none" && !scriptContent.trim())}
              onClick={() => void handleSaveSkill()}
            >
              {editingSkillId ? "保存技能" : "创建技能"}
            </Button>
          </div>
        </div>
      </Card>

      <Card
        className="settings-card"
        title={`加密密钥库（Secret Vault · ${secrets.length} 个）`}
        extra={
          <Button size="small" icon={<RefreshCw size={13} />} onClick={onRefreshSecrets} loading={secretsBusy}>
            刷新
          </Button>
        }
      >
        <Text type="secondary" style={{ display: "block", marginBottom: 12 }}>
          密钥使用 DataProtection 加密存储，脚本运行时仅通过环境变量按需注入，绝不暴露明文到对话或日志中。
        </Text>
        {secrets.length > 0 ? (
          <div className="settings-list" style={{ marginBottom: 16 }}>
            {secrets.map(sec => (
              <div key={sec.name} className="settings-row">
                <div className="settings-row-info">
                  <Space size={8}>
                    <Text code strong>{sec.name}</Text>
                    <Tag color="success">已加密存储</Tag>
                  </Space>
                  {sec.description ? <Text type="secondary">{sec.description}</Text> : null}
                </div>
                <Button size="small" danger icon={<Trash2 size={13} />} loading={secretsBusy} onClick={() => onDeleteSecret?.(sec.name)}>
                  删除
                </Button>
              </div>
            ))}
          </div>
        ) : null}
        {secretsNotice ? <Alert style={{ marginBottom: 12 }} type="info" showIcon title={secretsNotice} /> : null}
        <div className="settings-list">
          <div className="settings-row">
            <Text type="secondary">密钥变量名（大写+下划线）</Text>
            <Input style={{ width: 260 }} placeholder="例如 GITHUB_TOKEN" value={secretName} onChange={e => setSecretName(e.target.value)} />
          </div>
          <div className="settings-row">
            <Text type="secondary">密钥明文值</Text>
            <Input.Password style={{ width: 260 }} placeholder="输入后将加密保存" value={secretValue} onChange={e => setSecretValue(e.target.value)} />
          </div>
          <div className="settings-row">
            <Text type="secondary">备注</Text>
            <Input style={{ width: 260 }} placeholder="可选用途说明" value={secretDesc} onChange={e => setSecretDesc(e.target.value)} />
          </div>
          <div style={{ display: "flex", justifyContent: "flex-end" }}>
            <Button type="primary" loading={secretsBusy} disabled={!secretName.trim() || !secretValue.trim()} onClick={() => void handleSaveSecret()}>
              保存密钥
            </Button>
          </div>
        </div>
      </Card>
    </>
  );
}

function McpSettingsSection(props: {
  servers: readonly SettingsMcpServer[];
  busy: boolean;
  notice?: string;
  testResults: Readonly<Record<string, SettingsMcpTestResult>>;
  onRefresh?: () => void;
  onSave?: (input: SettingsMcpUpsertInput) => Promise<boolean> | void;
  onDelete?: (serverId: string) => void;
  onTest?: (serverId: string) => void;
}) {
  const { servers, busy, notice, testResults, onRefresh, onSave, onDelete, onTest } = props;
  const [editingId, setEditingId] = useState<string | undefined>();
  const [name, setName] = useState("");
  const [transport, setTransport] = useState<"stdio" | "http">("stdio");
  const [enabled, setEnabled] = useState(true);
  const [command, setCommand] = useState("");
  const [argsText, setArgsText] = useState("");
  const [envText, setEnvText] = useState("");
  const [endpointUrl, setEndpointUrl] = useState("");
  const [headersText, setHeadersText] = useState("");
  const [toolPolicy, setToolPolicy] = useState<"readOnlyAutoApprove" | "allowAll" | "disabled">("readOnlyAutoApprove");
  const [timeoutSeconds, setTimeoutSeconds] = useState(30);

  function resetForm(): void {
    setEditingId(undefined);
    setName("");
    setTransport("stdio");
    setEnabled(true);
    setCommand("");
    setArgsText("");
    setEnvText("");
    setEndpointUrl("");
    setHeadersText("");
    setToolPolicy("readOnlyAutoApprove");
    setTimeoutSeconds(30);
  }

  function startEdit(server: SettingsMcpServer): void {
    setEditingId(server.id);
    setName(server.name);
    setTransport(server.transport);
    setEnabled(server.enabled);
    setCommand(server.command ?? "");
    setArgsText(server.args.join(" "));
    setEnvText("");
    setEndpointUrl(server.endpointUrl ?? "");
    setHeadersText("");
    setToolPolicy(server.toolPolicy);
    setTimeoutSeconds(server.timeoutSeconds);
  }

  async function handleSubmit(): Promise<void> {
    if (!onSave) {
      return;
    }
    const parsedArgs = argsText.split(/\s+/).map(s => s.trim()).filter(Boolean);
    const parsedEnv = envText.trim().length > 0 ? parseKeyValueLines(envText) : (editingId ? null : undefined);
    const parsedHeaders = headersText.trim().length > 0 ? parseKeyValueLines(headersText) : (editingId ? null : undefined);

    const saved = await onSave({
      serverId: editingId,
      name: name.trim(),
      transport,
      enabled,
      command: transport === "stdio" ? command.trim() : null,
      args: transport === "stdio" ? parsedArgs : [],
      env: transport === "stdio" ? parsedEnv : null,
      endpointUrl: transport === "http" ? endpointUrl.trim() : null,
      headers: transport === "http" ? parsedHeaders : null,
      toolPolicy,
      timeoutSeconds
    });
    if (saved !== false) {
      resetForm();
    }
  }

  return (
    <>
      <Card
        className="settings-card"
        title="已接入 MCP 服务"
        extra={
          onRefresh ? (
            <Button size="small" icon={<RefreshCw size={13} />} onClick={onRefresh} loading={busy}>
              刷新
            </Button>
          ) : null
        }
      >
        {servers.length > 0 ? (
          <div className="settings-list">
            {servers.map(server => {
              const test = testResults[server.id];
              return (
                <div key={server.id} className="settings-row" style={{ alignItems: "flex-start" }}>
                  <div className="settings-row-info" style={{ flex: 1 }}>
                    <Space size={8} wrap>
                      <Text strong>{server.name}</Text>
                      <Tag>{server.transport.toUpperCase()}</Tag>
                      <Tag color={server.enabled ? "success" : "default"}>
                        {server.enabled ? "已启用" : "已停用"}
                      </Tag>
                      <Tag color={server.toolPolicy === "allowAll" ? "warning" : server.toolPolicy === "disabled" ? "error" : "blue"}>
                        {server.toolPolicy === "allowAll" ? "允许写操作" : server.toolPolicy === "disabled" ? "禁止调用" : "仅只读自动放行"}
                      </Tag>
                    </Space>
                    <Text type="secondary" style={{ display: "block", marginTop: 4 }}>
                      {server.transport === "stdio"
                        ? `${server.command ?? ""} ${server.args.join(" ")}`.trim()
                        : server.endpointUrl}
                    </Text>
                    {server.envKeys.length > 0 ? (
                      <Text type="secondary" style={{ fontSize: 12 }}>
                        环境变量键：{server.envKeys.join(", ")}
                      </Text>
                    ) : null}
                    {server.headerKeys.length > 0 ? (
                      <Text type="secondary" style={{ fontSize: 12 }}>
                        请求头键：{server.headerKeys.join(", ")}
                      </Text>
                    ) : null}
                    {test ? (
                      <div style={{ marginTop: 6 }}>
                        <Tag color={test.succeeded ? "success" : "error"}>
                          {test.succeeded ? `已发现 ${test.tools.length} 个工具` : `测试失败：${test.error ?? "未知错误"}`}
                        </Tag>
                        {test.succeeded && test.tools.length > 0 ? (
                          <Text type="secondary" style={{ fontSize: 12, display: "block", marginTop: 4 }}>
                            {test.tools.map(t => `${t.name}${t.isReadOnly ? "" : " (写)"}`).join(" · ")}
                          </Text>
                        ) : null}
                      </div>
                    ) : null}
                  </div>
                  <Space size={8}>
                    <Button size="small" onClick={() => onTest?.(server.id)} loading={busy}>
                      测试连接
                    </Button>
                    <Button size="small" onClick={() => startEdit(server)}>
                      编辑
                    </Button>
                    <Button
                      size="small"
                      danger
                      icon={<Trash2 size={13} />}
                      onClick={() => onDelete?.(server.id)}
                      loading={busy}
                    />
                  </Space>
                </div>
              );
            })}
          </div>
        ) : (
          <Text type="secondary">
            尚未配置外部 MCP 服务。在下方添加 GitHub、Notion、Obsidian 或本地 MCP 服务后，Jarvis 即可直接调用对应工具。
          </Text>
        )}
        {notice ? <Alert style={{ marginTop: 14 }} type="info" showIcon title={notice} /> : null}
      </Card>

      <Card
        className="settings-card"
        title={editingId ? `编辑 MCP 服务：${name}` : "添加 MCP 服务"}
        extra={editingId ? <Button size="small" onClick={resetForm}>取消编辑</Button> : null}
      >
        {!editingId ? (
          <div style={{ marginBottom: 14 }}>
            <Text type="secondary" style={{ display: "block", marginBottom: 8, fontSize: 12 }}>
              常用本地 Stdio MCP 一键预设（点击填充表单）：
            </Text>
            <Space wrap size={8}>
              {[
                { label: "Playwright 浏览器", name: "playwright", command: "npx", args: "-y @playwright/mcp@latest" },
                { label: "Filesystem 本地文件", name: "filesystem", command: "npx", args: "-y @modelcontextprotocol/server-filesystem /Users" },
                { label: "GitHub", name: "github", command: "npx", args: "-y @modelcontextprotocol/server-github" },
                { label: "Fetch 网页", name: "fetch", command: "uvx", args: "mcp-server-fetch" },
                { label: "SQLite", name: "sqlite", command: "uvx", args: "mcp-server-sqlite --db-path /tmp/jarvis.db" }
              ].map(preset => (
                <Button
                  key={preset.name}
                  size="small"
                  onClick={() => {
                    setName(preset.name);
                    setTransport("stdio");
                    setCommand(preset.command);
                    setArgsText(preset.args);
                    setEnabled(true);
                    setToolPolicy("readOnlyAutoApprove");
                  }}
                >
                  {preset.label}
                </Button>
              ))}
            </Space>
          </div>
        ) : null}
        <div className="settings-list">
          <div className="settings-row">
            <Text type="secondary">服务名称（字母/数字/-/_）</Text>
            <Input
              style={{ width: 260 }}
              placeholder="例如 github / obsidian"
              value={name}
              onChange={e => setName(e.target.value)}
            />
          </div>
          <div className="settings-row">
            <Text type="secondary">传输方式</Text>
            <Segmented
              value={transport}
              onChange={val => setTransport(val as "stdio" | "http")}
              options={[
                { label: "Stdio 本地进程", value: "stdio" },
                { label: "HTTP 远程服务", value: "http" }
              ]}
            />
          </div>
          <div className="settings-row">
            <Text type="secondary">启用状态</Text>
            <Switch checked={enabled} onChange={setEnabled} />
          </div>
          <div className="settings-row">
            <Text type="secondary">工具权限策略</Text>
            <Select
              style={{ width: 260 }}
              value={toolPolicy}
              onChange={val => setToolPolicy(val)}
              options={[
                { label: "仅只读自动放行（推荐）", value: "readOnlyAutoApprove" },
                { label: "允许全部工具（含写操作）", value: "allowAll" },
                { label: "禁用全部工具", value: "disabled" }
              ]}
            />
          </div>
          {transport === "stdio" ? (
            <>
              <div className="settings-row">
                <Text type="secondary">启动命令</Text>
                <Input
                  style={{ width: 320 }}
                  placeholder="例如 npx 或 node"
                  value={command}
                  onChange={e => setCommand(e.target.value)}
                />
              </div>
              <div className="settings-row">
                <Text type="secondary">命令参数（空格分隔）</Text>
                <Input
                  style={{ width: 320 }}
                  placeholder="例如 -y @modelcontextprotocol/server-github"
                  value={argsText}
                  onChange={e => setArgsText(e.target.value)}
                />
              </div>
              <div className="settings-row" style={{ alignItems: "flex-start" }}>
                <Text type="secondary">环境变量（每行 KEY=VALUE）</Text>
                <Input.TextArea
                  style={{ width: 320 }}
                  rows={3}
                  placeholder={editingId ? "留空则保留已加密保存的环境变量" : "GITHUB_PERSONAL_ACCESS_TOKEN=ghp_..."}
                  value={envText}
                  onChange={e => setEnvText(e.target.value)}
                />
              </div>
            </>
          ) : (
            <>
              <div className="settings-row">
                <Text type="secondary">HTTP Endpoint URL</Text>
                <Input
                  style={{ width: 320 }}
                  placeholder="https://example.com/mcp"
                  value={endpointUrl}
                  onChange={e => setEndpointUrl(e.target.value)}
                />
              </div>
              <div className="settings-row" style={{ alignItems: "flex-start" }}>
                <Text type="secondary">请求头（每行 Key=Value）</Text>
                <Input.TextArea
                  style={{ width: 320 }}
                  rows={3}
                  placeholder={editingId ? "留空则保留已加密保存的请求头" : "Authorization=Bearer ..."}
                  value={headersText}
                  onChange={e => setHeadersText(e.target.value)}
                />
              </div>
            </>
          )}
          <div className="settings-row">
            <Text type="secondary">超时时间（5–120 秒）</Text>
            <Input
              type="number"
              style={{ width: 120 }}
              min={5}
              max={120}
              value={timeoutSeconds}
              onChange={e => setTimeoutSeconds(Math.max(5, Math.min(120, Number(e.target.value) || 30)))}
            />
          </div>
          <div style={{ display: "flex", justifyContent: "flex-end", marginTop: 8 }}>
            <Button
              type="primary"
              loading={busy}
              disabled={!name.trim() || (transport === "stdio" ? !command.trim() : !endpointUrl.trim())}
              onClick={() => void handleSubmit()}
            >
              {editingId ? "保存修改" : "添加 MCP 服务"}
            </Button>
          </div>
        </div>
      </Card>
    </>
  );
}

function RoutinesSettingsSection(props: {
  routines: readonly SettingsRoutineItem[];
  skills: readonly SettingsSkillItem[];
  busy: boolean;
  notice?: string;
  onRefresh?: () => void;
  onSave?: (input: SettingsRoutineUpsertInput) => Promise<boolean> | void;
  onDelete?: (routineId: string) => void;
  onRunNow?: (routineId: string) => void;
}) {
  const { routines, skills, busy, notice, onRefresh, onSave, onDelete, onRunNow } = props;
  const [editingId, setEditingId] = useState<string | undefined>();
  const [name, setName] = useState("");
  const [actionKind, setActionKind] = useState<"dailyBriefing" | "agentPrompt" | "skill">("dailyBriefing");
  const [scheduleKind, setScheduleKind] = useState<"daily" | "weekdays" | "weekly" | "intervalMinutes">("daily");
  const [hourOfDay, setHourOfDay] = useState(9);
  const [minuteOfHour, setMinuteOfHour] = useState(0);
  const [dayOfWeek, setDayOfWeek] = useState(5);
  const [intervalMinutes, setIntervalMinutes] = useState(60);
  const [prompt, setPrompt] = useState("");
  const [skillId, setSkillId] = useState<string | undefined>();
  const [skillArgumentsJson, setSkillArgumentsJson] = useState("");
  const [enabled, setEnabled] = useState(true);

  const executableSkills = skills.filter(s => s.runtimeKind !== "none" && s.enabled);

  function resetForm(): void {
    setEditingId(undefined);
    setName("");
    setActionKind("dailyBriefing");
    setScheduleKind("daily");
    setHourOfDay(9);
    setMinuteOfHour(0);
    setDayOfWeek(5);
    setIntervalMinutes(60);
    setPrompt("");
    setSkillId(undefined);
    setSkillArgumentsJson("");
    setEnabled(true);
  }

  function startEdit(item: SettingsRoutineItem): void {
    setEditingId(item.id);
    setName(item.name);
    setActionKind(item.actionKind);
    setScheduleKind(item.scheduleKind);
    setHourOfDay(item.hourOfDay);
    setMinuteOfHour(item.minuteOfHour);
    setDayOfWeek(item.dayOfWeek ?? 5);
    setIntervalMinutes(item.intervalMinutes ?? 60);
    setPrompt(item.prompt ?? "");
    setSkillId(item.skillId ?? undefined);
    setSkillArgumentsJson(item.skillArgumentsJson ?? "");
    setEnabled(item.enabled);
  }

  async function handleSubmit(): Promise<void> {
    if (!onSave) {
      return;
    }
    const saved = await onSave({
      routineId: editingId,
      name: name.trim(),
      actionKind,
      scheduleKind,
      prompt: actionKind === "agentPrompt" ? prompt.trim() : null,
      skillId: actionKind === "skill" ? (skillId ?? null) : null,
      skillArgumentsJson: actionKind === "skill" && skillArgumentsJson.trim() ? skillArgumentsJson.trim() : null,
      hourOfDay,
      minuteOfHour,
      dayOfWeek: scheduleKind === "weekly" ? dayOfWeek : null,
      intervalMinutes: scheduleKind === "intervalMinutes" ? intervalMinutes : null,
      enabled
    });
    if (saved !== false) {
      resetForm();
    }
  }

  return (
    <>
      <Card
        className="settings-card"
        title="定时例程与每日简报"
        extra={
          onRefresh ? (
            <Button size="small" icon={<RefreshCw size={13} />} onClick={onRefresh} loading={busy}>
              刷新
            </Button>
          ) : null
        }
      >
        {routines.length > 0 ? (
          <div className="settings-list">
            {routines.map(item => (
              <div key={item.id} className="settings-row" style={{ alignItems: "flex-start" }}>
                <div className="settings-row-info" style={{ flex: 1 }}>
                  <Space size={8} wrap>
                    <Text strong>{item.name}</Text>
                    <Tag>{item.actionKind === "dailyBriefing" ? "每日简报" : "Agent 指令"}</Tag>
                    <Tag>{item.scheduleKind}</Tag>
                    <Tag color={item.enabled ? "success" : "default"}>
                      {item.enabled ? "已启用" : "已停用"}
                    </Tag>
                  </Space>
                  <Text type="secondary" style={{ display: "block", marginTop: 4 }}>
                    {item.scheduleKind === "intervalMinutes"
                      ? `每 ${item.intervalMinutes ?? 60} 分钟`
                      : `${String(item.hourOfDay).padStart(2, "0")}:${String(item.minuteOfHour).padStart(2, "0")}`}
                    {item.nextRunAtMs ? ` · 下次运行 ${new Date(item.nextRunAtMs).toLocaleString()}` : ""}
                  </Text>
                  {item.lastSummary ? (
                    <Text type="secondary" style={{ fontSize: 12, display: "block", marginTop: 4 }}>
                      上次结果：{item.lastSummary.slice(0, 160)}
                    </Text>
                  ) : null}
                  {item.lastError ? (
                    <Text type="danger" style={{ fontSize: 12, display: "block", marginTop: 4 }}>
                      错误：{item.lastError}
                    </Text>
                  ) : null}
                </div>
                <Space size={8}>
                  <Button size="small" icon={<Play size={12} />} onClick={() => onRunNow?.(item.id)} loading={busy}>
                    立即运行
                  </Button>
                  <Button size="small" onClick={() => startEdit(item)}>
                    编辑
                  </Button>
                  <Button size="small" danger icon={<Trash2 size={13} />} onClick={() => onDelete?.(item.id)} loading={busy} />
                </Space>
              </div>
            ))}
          </div>
        ) : (
          <Text type="secondary">尚未配置定时简报。可在下方创建一个每天 09:00 的晨间简报，汇总日程、提醒与未读邮件。</Text>
        )}
        {notice ? <Alert style={{ marginTop: 14 }} type="info" showIcon title={notice} /> : null}
      </Card>

      <Card
        className="settings-card"
        title={editingId ? `编辑定时例程：${name}` : "新建定时例程"}
        extra={editingId ? <Button size="small" onClick={resetForm}>取消编辑</Button> : null}
      >
        <div className="settings-list">
          <div className="settings-row">
            <Text type="secondary">名称</Text>
            <Input style={{ width: 260 }} placeholder="例如 晨间简报" value={name} onChange={e => setName(e.target.value)} />
          </div>
          <div className="settings-row">
            <Text type="secondary">任务类型</Text>
            <Segmented
              value={actionKind}
              onChange={val => setActionKind(val as "dailyBriefing" | "agentPrompt" | "skill")}
              options={[
                { label: "每日综合简报", value: "dailyBriefing" },
                { label: "自定义 Agent 指令", value: "agentPrompt" },
                { label: "定时运行技能（零 Token）", value: "skill" }
              ]}
            />
          </div>
          <div className="settings-row">
            <Text type="secondary">调度周期</Text>
            <Select
              style={{ width: 220 }}
              value={scheduleKind}
              onChange={val => setScheduleKind(val)}
              options={[
                { label: "每天", value: "daily" },
                { label: "工作日（周一至五）", value: "weekdays" },
                { label: "每周固定一天", value: "weekly" },
                { label: "固定间隔（分钟）", value: "intervalMinutes" }
              ]}
            />
          </div>
          {scheduleKind === "intervalMinutes" ? (
            <div className="settings-row">
              <Text type="secondary">间隔分钟（15–10080）</Text>
              <Input
                type="number"
                style={{ width: 140 }}
                min={15}
                max={10080}
                value={intervalMinutes}
                onChange={e => setIntervalMinutes(Math.max(15, Number(e.target.value) || 60))}
              />
            </div>
          ) : (
            <div className="settings-row">
              <Text type="secondary">触发时间（时 : 分）</Text>
              <Space size={8}>
                <Input
                  type="number"
                  style={{ width: 80 }}
                  min={0}
                  max={23}
                  value={hourOfDay}
                  onChange={e => setHourOfDay(Math.max(0, Math.min(23, Number(e.target.value) || 0)))}
                />
                <Text>:</Text>
                <Input
                  type="number"
                  style={{ width: 80 }}
                  min={0}
                  max={59}
                  value={minuteOfHour}
                  onChange={e => setMinuteOfHour(Math.max(0, Math.min(59, Number(e.target.value) || 0)))}
                />
                {scheduleKind === "weekly" ? (
                  <Select
                    style={{ width: 110 }}
                    value={dayOfWeek}
                    onChange={setDayOfWeek}
                    options={[
                      { label: "周日", value: 0 },
                      { label: "周一", value: 1 },
                      { label: "周二", value: 2 },
                      { label: "周三", value: 3 },
                      { label: "周四", value: 4 },
                      { label: "周五", value: 5 },
                      { label: "周六", value: 6 }
                    ]}
                  />
                ) : null}
              </Space>
            </div>
          )}
          {actionKind === "agentPrompt" ? (
            <div className="settings-row" style={{ alignItems: "flex-start" }}>
              <Text type="secondary">执行指令</Text>
              <Input.TextArea
                style={{ width: 320 }}
                rows={3}
                placeholder="例如：帮我总结本周待办提醒和未读邮件，生成周报草稿"
                value={prompt}
                onChange={e => setPrompt(e.target.value)}
              />
            </div>
          ) : null}
          {actionKind === "skill" ? (
            <>
              <div className="settings-row">
                <Text type="secondary">选择已信任技能</Text>
                <Select
                  style={{ width: 320 }}
                  placeholder="选择要定时运行的技能"
                  value={skillId}
                  onChange={setSkillId}
                  options={executableSkills.map(s => ({
                    value: s.id,
                    label: `${s.title} (${s.slug})${s.trustMode === "trustedAutoRun" ? "" : " [需先设为信任]"}`
                  }))}
                />
              </div>
              <div className="settings-row" style={{ alignItems: "flex-start" }}>
                <Text type="secondary">技能参数 (可选 JSON)</Text>
                <Input.TextArea
                  style={{ width: 320, fontFamily: "monospace" }}
                  rows={2}
                  placeholder='{"urls": ["https://example.com"]}'
                  value={skillArgumentsJson}
                  onChange={e => setSkillArgumentsJson(e.target.value)}
                />
              </div>
            </>
          ) : null}
          <div className="settings-row">
            <Text type="secondary">启用</Text>
            <Switch checked={enabled} onChange={setEnabled} />
          </div>
          <div style={{ display: "flex", justifyContent: "flex-end", marginTop: 8 }}>
            <Button
              type="primary"
              loading={busy}
              disabled={!name.trim() || (actionKind === "agentPrompt" && !prompt.trim()) || (actionKind === "skill" && !skillId)}
              onClick={() => void handleSubmit()}
            >
              {editingId ? "保存例程" : "创建例程"}
            </Button>
          </div>
        </div>
      </Card>
    </>
  );
}

function MemorySettingsSection(props: {
  items: readonly SettingsMemoryItem[];
  busy: boolean;
  query: string;
  onQueryChange?: (query: string) => void;
  onRefresh?: (query?: string) => void;
  onRetract?: (memoryId: string) => void;
}) {
  const { items, busy, query, onQueryChange, onRefresh, onRetract } = props;
  return (
    <Card
      className="settings-card"
      title={`长期记忆管理（${items.length} 条）`}
      extra={
        <Space size={8}>
          <Input
            size="small"
            style={{ width: 200 }}
            placeholder="搜索键名或内容…"
            value={query}
            onChange={e => onQueryChange?.(e.target.value)}
            onPressEnter={() => onRefresh?.(query)}
          />
          <Button size="small" icon={<RefreshCw size={13} />} onClick={() => onRefresh?.(query)} loading={busy}>
            查询
          </Button>
        </Space>
      }
    >
      {items.length > 0 ? (
        <div className="settings-list">
          {items.map(item => (
            <div key={item.memoryId} className="settings-row" style={{ alignItems: "flex-start" }}>
              <div className="settings-row-info" style={{ flex: 1 }}>
                <Text strong>{item.key}</Text>
                <Text type="secondary" style={{ display: "block", marginTop: 2 }}>{item.value}</Text>
              </div>
              <Button
                size="small"
                danger
                icon={<Trash2 size={13} />}
                onClick={() => onRetract?.(item.memoryId)}
                loading={busy}
              >
                遗忘
              </Button>
            </div>
          ))}
        </div>
      ) : (
        <Text type="secondary">暂无匹配的长期记忆。</Text>
      )}
    </Card>
  );
}

function ShortcutSettingsSection(props: {
  status?: SettingsShortcutStatus;
  busy: boolean;
  notice?: string;
  onRefresh?: () => void;
  onSave?: (input: SettingsShortcutUpdateInput) => Promise<boolean> | void;
  onOpenScreenSettings?: () => void;
}) {
  const { status, busy, notice, onRefresh, onSave, onOpenScreenSettings } = props;
  const [enabled, setEnabled] = useState(status?.config.enabled ?? true);
  const [toggleWindow, setToggleWindow] = useState(status?.config.toggleWindow ?? "CommandOrControl+Shift+Space");
  const [captureScreen, setCaptureScreen] = useState(status?.config.captureScreen ?? "CommandOrControl+Shift+A");
  const [pasteClipboard, setPasteClipboard] = useState(status?.config.pasteClipboard ?? "CommandOrControl+Shift+V");
  const [syncedUpdatedAt, setSyncedUpdatedAt] = useState<string | undefined>(status?.config.updatedAt);

  if (status && status.config.updatedAt !== syncedUpdatedAt) {
    setSyncedUpdatedAt(status.config.updatedAt);
    setEnabled(status.config.enabled);
    setToggleWindow(status.config.toggleWindow);
    setCaptureScreen(status.config.captureScreen);
    setPasteClipboard(status.config.pasteClipboard);
  }

  const permLabel = status?.screenPermission === "granted"
    ? "已授权"
    : status?.screenPermission === "denied" || status?.screenPermission === "restricted"
      ? "未授权（需前往系统设置开启）"
      : status?.screenPermission ?? "未知";

  return (
    <Card
      className="settings-card"
      title="全局快捷键与截屏感知"
      extra={
        <Space size={8}>
          {onRefresh ? (
            <Button size="small" icon={<RefreshCw size={13} />} onClick={onRefresh} loading={busy}>
              刷新状态
            </Button>
          ) : null}
        </Space>
      }
    >
      {notice ? <Alert style={{ marginBottom: 12 }} type="info" showIcon title={notice} /> : null}
      <div className="settings-list">
        <div className="settings-row">
          <div className="settings-row-info">
            <Text strong>启用全局快捷键</Text>
            <Text type="secondary">在任意应用前台一键唤起 Jarvis、截屏提问或贴入剪贴板</Text>
          </div>
          <Switch checked={enabled} onChange={setEnabled} disabled={busy} />
        </div>

        <div className="settings-row">
          <div className="settings-row-info">
            <Space size={8}>
              <Text strong>显示 / 隐藏 Jarvis</Text>
              <Tag color={status?.registered.toggleWindow ? "success" : "default"}>
                {status?.registered.toggleWindow ? "已生效" : "未注册"}
              </Tag>
            </Space>
            <Text type="secondary">例如 CommandOrControl+Shift+Space</Text>
          </div>
          <Input
            style={{ width: 240 }}
            value={toggleWindow}
            disabled={busy}
            onChange={e => setToggleWindow(e.target.value)}
          />
        </div>

        <div className="settings-row">
          <div className="settings-row-info">
            <Space size={8}>
              <Text strong>全局截屏并提问</Text>
              <Tag color={status?.registered.captureScreen ? "success" : "default"}>
                {status?.registered.captureScreen ? "已生效" : "未注册"}
              </Tag>
            </Space>
            <Text type="secondary">自动隐藏主窗口截取当前屏幕并附带到输入框</Text>
          </div>
          <Input
            style={{ width: 240 }}
            value={captureScreen}
            disabled={busy}
            onChange={e => setCaptureScreen(e.target.value)}
          />
        </div>

        <div className="settings-row">
          <div className="settings-row-info">
            <Space size={8}>
              <Text strong>唤起并贴入剪贴板</Text>
              <Tag color={status?.registered.pasteClipboard ? "success" : "default"}>
                {status?.registered.pasteClipboard ? "已生效" : "未注册"}
              </Tag>
            </Space>
            <Text type="secondary">自动识别剪贴板图片或文本并填充到当前对话</Text>
          </div>
          <Input
            style={{ width: 240 }}
            value={pasteClipboard}
            disabled={busy}
            onChange={e => setPasteClipboard(e.target.value)}
          />
        </div>

        <div className="settings-row">
          <div className="settings-row-info">
            <Text strong>屏幕录制权限</Text>
            <Text type="secondary">当前状态：{permLabel}</Text>
          </div>
          {onOpenScreenSettings ? (
            <Button size="small" onClick={onOpenScreenSettings}>
              打开系统权限设置
            </Button>
          ) : null}
        </div>

        <div style={{ display: "flex", justifyContent: "flex-end", gap: 8, marginTop: 8 }}>
          <Button
            disabled={busy}
            onClick={() => {
              const defaults = {
                enabled: true,
                toggleWindow: "CommandOrControl+Shift+Space",
                captureScreen: "CommandOrControl+Shift+A",
                pasteClipboard: "CommandOrControl+Shift+V"
              };
              setEnabled(defaults.enabled);
              setToggleWindow(defaults.toggleWindow);
              setCaptureScreen(defaults.captureScreen);
              setPasteClipboard(defaults.pasteClipboard);
              void onSave?.(defaults);
            }}
          >
            恢复默认
          </Button>
          <Button
            type="primary"
            loading={busy}
            onClick={() => void onSave?.({
              enabled,
              toggleWindow,
              captureScreen,
              pasteClipboard
            })}
          >
            保存并生效
          </Button>
        </div>
      </div>
    </Card>
  );
}

function ProjectProfilesSettingsSection(props: {
  profiles: readonly SettingsProjectProfileItem[];
  busy: boolean;
  notice?: string;
  canPickDirectory: boolean;
  currentWorkspaceRoot?: string;
  onPickDirectory: () => void;
  onRefresh?: () => void;
  onSave?: (input: SettingsProjectProfileUpsertInput) => Promise<boolean> | void;
  onDelete?: (profileId: string) => void;
  onApply?: (profile: SettingsProjectProfileItem) => void;
}) {
  const { profiles, busy, notice, currentWorkspaceRoot, onRefresh, onSave, onDelete, onApply } = props;
  const [editingId, setEditingId] = useState<string | undefined>();
  const [name, setName] = useState("");
  const [rootPath, setRootPath] = useState("");
  const [description, setDescription] = useState("");
  const [allowWriteFiles, setAllowWriteFiles] = useState(false);
  const [allowRunCommands, setAllowRunCommands] = useState(false);
  const [allowNetwork, setAllowNetwork] = useState(false);
  const [isDefault, setIsDefault] = useState(false);

  function resetForm(): void {
    setEditingId(undefined);
    setName("");
    setRootPath("");
    setDescription("");
    setAllowWriteFiles(false);
    setAllowRunCommands(false);
    setAllowNetwork(false);
    setIsDefault(false);
  }

  function startEdit(profile: SettingsProjectProfileItem): void {
    setEditingId(profile.id);
    setName(profile.name);
    setRootPath(profile.rootPath);
    setDescription(profile.description ?? "");
    setAllowWriteFiles(profile.allowWriteFiles);
    setAllowRunCommands(profile.allowRunCommands);
    setAllowNetwork(profile.allowNetwork);
    setIsDefault(profile.isDefault);
  }

  async function handleSubmit(): Promise<void> {
    if (!onSave) {
      return;
    }
    const saved = await onSave({
      profileId: editingId,
      name: name.trim(),
      rootPath: rootPath.trim(),
      description: description.trim() || null,
      allowWriteFiles,
      allowRunCommands,
      allowNetwork,
      isDefault
    });
    if (saved !== false) {
      resetForm();
    }
  }

  return (
    <>
      <Card
        className="settings-card"
        title="常用项目预设（Project Profiles）"
        extra={
          onRefresh ? (
            <Button size="small" icon={<RefreshCw size={13} />} onClick={onRefresh} loading={busy}>
              刷新
            </Button>
          ) : null
        }
      >
        {profiles.length > 0 ? (
          <div className="settings-list">
            {profiles.map(profile => (
              <div key={profile.id} className="settings-row" style={{ alignItems: "flex-start" }}>
                <div className="settings-row-info" style={{ flex: 1 }}>
                  <Space size={8} wrap>
                    <Text strong>{profile.name}</Text>
                    {profile.isDefault ? <Tag color="blue">默认</Tag> : null}
                    {profile.allowWriteFiles ? <Tag color="warning">可写</Tag> : null}
                    {profile.allowRunCommands ? <Tag color="warning">可执行</Tag> : null}
                  </Space>
                  <Text type="secondary" style={{ display: "block", marginTop: 4 }}>{profile.rootPath}</Text>
                  {profile.description ? (
                    <Text type="secondary" style={{ fontSize: 12 }}>{profile.description}</Text>
                  ) : null}
                </div>
                <Space size={8}>
                  <Button size="small" type="primary" ghost onClick={() => onApply?.(profile)}>
                    切换为此工作区
                  </Button>
                  <Button size="small" onClick={() => startEdit(profile)}>
                    编辑
                  </Button>
                  <Button size="small" danger icon={<Trash2 size={13} />} onClick={() => onDelete?.(profile.id)} loading={busy} />
                </Space>
              </div>
            ))}
          </div>
        ) : (
          <Text type="secondary">尚未保存项目预设。保存后可在对话中直接提及项目名自动关联目录与权限。</Text>
        )}
        {notice ? <Alert style={{ marginTop: 14 }} type="info" showIcon title={notice} /> : null}
      </Card>

      <Card
        className="settings-card"
        title={editingId ? `编辑项目预设：${name}` : "添加项目预设"}
        extra={
          <Space size={8}>
            {currentWorkspaceRoot ? (
              <Button size="small" onClick={() => setRootPath(currentWorkspaceRoot)}>填入当前工作区路径</Button>
            ) : null}
            {editingId ? <Button size="small" onClick={resetForm}>取消编辑</Button> : null}
          </Space>
        }
      >
        <div className="settings-list">
          <div className="settings-row">
            <Text type="secondary">项目名称</Text>
            <Input style={{ width: 260 }} placeholder="例如 jarvis" value={name} onChange={e => setName(e.target.value)} />
          </div>
          <div className="settings-row">
            <Text type="secondary">绝对路径</Text>
            <Input style={{ width: 320 }} placeholder="/Users/.../projects/jarvis" value={rootPath} onChange={e => setRootPath(e.target.value)} />
          </div>
          <div className="settings-row">
            <Text type="secondary">说明（可选）</Text>
            <Input style={{ width: 320 }} placeholder="例如 个人助手主仓库" value={description} onChange={e => setDescription(e.target.value)} />
          </div>
          <div className="settings-row">
            <Text type="secondary">允许写文件（需审批）</Text>
            <Switch checked={allowWriteFiles} onChange={setAllowWriteFiles} />
          </div>
          <div className="settings-row">
            <Text type="secondary">允许执行命令（需审批）</Text>
            <Switch checked={allowRunCommands} onChange={setAllowRunCommands} />
          </div>
          <div className="settings-row">
            <Text type="secondary">允许联网</Text>
            <Switch checked={allowNetwork} onChange={setAllowNetwork} />
          </div>
          <div className="settings-row">
            <Text type="secondary">设为默认项目</Text>
            <Switch checked={isDefault} onChange={setIsDefault} />
          </div>
          <div style={{ display: "flex", justifyContent: "flex-end", marginTop: 8 }}>
            <Button
              type="primary"
              loading={busy}
              disabled={!name.trim() || !rootPath.trim()}
              onClick={() => void handleSubmit()}
            >
              {editingId ? "保存预设" : "添加预设"}
            </Button>
          </div>
        </div>
      </Card>
    </>
  );
}

function arrayBufferToBase64(buffer: ArrayBuffer): string {
  const bytes = new Uint8Array(buffer);
  let binary = "";
  const chunkSize = 0x8000;
  for (let i = 0; i < bytes.length; i += chunkSize) {
    binary += String.fromCharCode(...bytes.subarray(i, i + chunkSize));
  }
  return btoa(binary);
}

function KnowledgeSettingsSection(props: {
  status: SettingsKnowledgeStatus | null;
  documents: readonly SettingsKnowledgeDocument[];
  folders: readonly SettingsKnowledgeFolder[];
  searchHits: readonly SettingsKnowledgeSearchHit[];
  searchMode: string | null;
  busy: boolean;
  notice?: string;
  onRefresh?: () => void;
  onReindex?: () => void;
  onSearch?: (query: string, sourceKind?: string | null) => Promise<void> | void;
  onSaveNote?: (input: SettingsKnowledgeNoteUpsertInput) => Promise<boolean> | void;
  onUploadDocument?: (input: SettingsKnowledgeUploadInput) => Promise<boolean> | void;
  onDeleteDocument?: (documentId: string) => void;
  onSaveFolder?: (input: SettingsKnowledgeFolderUpsertInput) => Promise<boolean> | void;
  onDeleteFolder?: (sourceId: string) => void;
  onSyncFolder?: (sourceId: string) => void;
  onPickFolderPath?: () => Promise<string | undefined>;
}) {
  const {
    status,
    documents,
    folders,
    searchHits,
    searchMode,
    busy,
    notice,
    onRefresh,
    onReindex,
    onSearch,
    onSaveNote,
    onUploadDocument,
    onDeleteDocument,
    onSaveFolder,
    onDeleteFolder,
    onSyncFolder,
    onPickFolderPath
  } = props;

  const [searchQuery, setSearchQuery] = useState("");
  const [sourceFilter, setSourceFilter] = useState<string>("all");

  const [folderName, setFolderName] = useState("");
  const [folderPath, setFolderPath] = useState("");
  const [folderExtensions, setFolderExtensions] = useState(".md, .txt, .pdf, .cs, .ts");
  const [folderInterval, setFolderInterval] = useState(30);
  const [folderEnabled, setFolderEnabled] = useState(true);

  const [noteTitle, setNoteTitle] = useState("");
  const [noteContent, setNoteContent] = useState("");
  const [noteTags, setNoteTags] = useState("");

  async function handlePickFolder(): Promise<void> {
    if (!onPickFolderPath) {
      return;
    }
    const picked = await onPickFolderPath();
    if (picked) {
      setFolderPath(picked);
      if (!folderName.trim()) {
        const parts = picked.split(/[/\\]/).filter(Boolean);
        const last = parts[parts.length - 1];
        if (last) {
          setFolderName(last);
        }
      }
    }
  }

  async function handleAddFolder(): Promise<void> {
    if (!onSaveFolder || !folderName.trim() || !folderPath.trim()) {
      return;
    }
    const saved = await onSaveFolder({
      name: folderName.trim(),
      rootPath: folderPath.trim(),
      includeExtensions: parseRuleList(folderExtensions),
      enabled: folderEnabled,
      autoSyncIntervalMinutes: folderInterval
    });
    if (saved !== false) {
      setFolderName("");
      setFolderPath("");
    }
  }

  async function handleAddNote(): Promise<void> {
    if (!onSaveNote || !noteTitle.trim() || !noteContent.trim()) {
      return;
    }
    const saved = await onSaveNote({
      title: noteTitle.trim(),
      content: noteContent.trim(),
      tags: parseRuleList(noteTags)
    });
    if (saved !== false) {
      setNoteTitle("");
      setNoteContent("");
      setNoteTags("");
    }
  }

  async function handleFileSelect(event: React.ChangeEvent<HTMLInputElement>): Promise<void> {
    const file = event.target.files?.[0];
    event.target.value = "";
    if (!file || !onUploadDocument) {
      return;
    }
    const buffer = await file.arrayBuffer();
    const base64Data = arrayBufferToBase64(buffer);
    const contentType = file.type || (file.name.toLowerCase().endsWith(".pdf")
      ? "application/pdf"
      : file.name.toLowerCase().endsWith(".md")
        ? "text/markdown"
        : "text/plain");
    await onUploadDocument({
      fileName: file.name,
      contentType,
      base64Data,
      title: file.name
    });
  }

  const filteredDocuments = sourceFilter === "all"
    ? documents
    : documents.filter(doc => doc.sourceKind === sourceFilter);

  return (
    <>
      <Card
        className="settings-card"
        title="知识库状态与混合检索（FTS5 + Embedding）"
        extra={
          <Space size={8}>
            {onReindex ? (
              <Button size="small" onClick={onReindex} loading={busy}>
                补全向量索引
              </Button>
            ) : null}
            {onRefresh ? (
              <Button size="small" icon={<RefreshCw size={13} />} onClick={onRefresh} loading={busy}>
                刷新
              </Button>
            ) : null}
          </Space>
        }
      >
        <div className="settings-list">
          <Space size={8} wrap>
            <Tag color="blue">文档：{status?.documentCount ?? documents.length}</Tag>
            <Tag>分块：{status?.chunkCount ?? 0}</Tag>
            <Tag color={status?.embeddingConfigured ? "success" : "default"}>
              {status?.embeddingConfigured
                ? `向量：${status.embeddingProvider} / ${status.embeddingModel ?? ""}`
                : "向量：未配置（自动降级 FTS5）"}
            </Tag>
            <Tag>已向量化分块：{status?.embeddedChunkCount ?? 0}/{status?.chunkCount ?? 0}</Tag>
            <Tag>已向量化记忆：{status?.embeddedMemoryCount ?? 0}/{status?.activeMemoryCount ?? 0}</Tag>
          </Space>

          <Space.Compact style={{ width: "100%", marginTop: 8 }}>
            <Input
              placeholder="输入关键词或自然语言问题测试检索，例如：Obsidian 规范 / DMIT 账单"
              value={searchQuery}
              onChange={e => setSearchQuery(e.target.value)}
              onPressEnter={() => void onSearch?.(searchQuery, sourceFilter === "all" ? null : sourceFilter)}
            />
            <Button
              type="primary"
              icon={<Search size={14} />}
              loading={busy}
              disabled={!searchQuery.trim()}
              onClick={() => void onSearch?.(searchQuery, sourceFilter === "all" ? null : sourceFilter)}
            >
              检索
            </Button>
          </Space.Compact>

          {searchMode ? (
            <Text type="secondary" style={{ fontSize: 12 }}>
              本次检索模式：<Tag>{searchMode}</Tag> · 命中 {searchHits.length} 条
            </Text>
          ) : null}

          {searchHits.length > 0 ? (
            <div className="settings-list" style={{ marginTop: 6 }}>
              {searchHits.map(hit => (
                <div key={hit.chunkId} className="settings-row" style={{ alignItems: "flex-start" }}>
                  <div className="settings-row-info" style={{ flex: 1 }}>
                    <Space size={6} wrap>
                      <Text strong>{hit.documentTitle}</Text>
                      <Tag>{hit.sourceKind}</Tag>
                      {hit.headingPath ? <Tag color="geekblue">{hit.headingPath}</Tag> : null}
                      <Tag color="green">score={hit.score.toFixed(4)}</Tag>
                    </Space>
                    <Text type="secondary" style={{ display: "block", marginTop: 4, whiteSpace: "pre-wrap" }}>
                      {hit.snippet}
                    </Text>
                  </div>
                </div>
              ))}
            </div>
          ) : null}

          {notice ? <Alert style={{ marginTop: 8 }} type="info" showIcon title={notice} /> : null}
        </div>
      </Card>

      <Card className="settings-card" title="本地目录同步（如 Obsidian / 文档目录）">
        <div className="settings-list">
          {folders.length > 0 ? (
            folders.map(folder => (
              <div key={folder.id} className="settings-row" style={{ alignItems: "flex-start" }}>
                <div className="settings-row-info" style={{ flex: 1 }}>
                  <Space size={8} wrap>
                    <Text strong>{folder.name}</Text>
                    <Tag color={folder.enabled ? "success" : "default"}>{folder.enabled ? "自动同步" : "仅手动"}</Tag>
                    <Tag>{folder.autoSyncIntervalMinutes} 分钟</Tag>
                  </Space>
                  <Text code style={{ display: "block", marginTop: 4 }}>{folder.rootPath}</Text>
                  {folder.lastSyncSummary ? (
                    <Text type="secondary" style={{ fontSize: 12 }}>{folder.lastSyncSummary}</Text>
                  ) : null}
                  {folder.lastSyncError ? (
                    <Text type="danger" style={{ fontSize: 12, display: "block" }}>{folder.lastSyncError}</Text>
                  ) : null}
                </div>
                <Space size={6}>
                  <Button size="small" icon={<RefreshCw size={12} />} loading={busy} onClick={() => onSyncFolder?.(folder.id)}>
                    立即同步
                  </Button>
                  <Button size="small" danger icon={<Trash2 size={12} />} loading={busy} onClick={() => onDeleteFolder?.(folder.id)} />
                </Space>
              </div>
            ))
          ) : (
            <Text type="secondary">尚未添加本地目录。添加后将按内容哈希增量索引 MD/TXT/PDF/代码文件。</Text>
          )}

          <Divider style={{ margin: "10px 0" }} />

          <div className="settings-row">
            <Text type="secondary">名称</Text>
            <Input style={{ width: 280 }} placeholder="例如 Obsidian 笔记库" value={folderName} onChange={e => setFolderName(e.target.value)} />
          </div>
          <div className="settings-row">
            <Text type="secondary">本地绝对路径</Text>
            <Space size={6}>
              <Input style={{ width: 260 }} placeholder="/Users/.../ObsidianVault" value={folderPath} onChange={e => setFolderPath(e.target.value)} />
              {onPickFolderPath ? (
                <Button icon={<FolderOpen size={13} />} onClick={() => void handlePickFolder()}>选择</Button>
              ) : null}
            </Space>
          </div>
          <div className="settings-row">
            <Text type="secondary">扩展名</Text>
            <Input style={{ width: 280 }} value={folderExtensions} onChange={e => setFolderExtensions(e.target.value)} />
          </div>
          <div className="settings-row">
            <Text type="secondary">自动同步间隔（分钟）</Text>
            <Input
              type="number"
              style={{ width: 120 }}
              min={0}
              max={10080}
              value={folderInterval}
              onChange={e => setFolderInterval(Number(e.target.value) || 0)}
            />
          </div>
          <div className="settings-row">
            <Text type="secondary">启用定时同步</Text>
            <Switch checked={folderEnabled} onChange={setFolderEnabled} />
          </div>
          <div style={{ display: "flex", justifyContent: "flex-end" }}>
            <Button
              type="primary"
              icon={<Plus size={13} />}
              loading={busy}
              disabled={!folderName.trim() || !folderPath.trim()}
              onClick={() => void handleAddFolder()}
            >
              添加同步目录
            </Button>
          </div>
        </div>
      </Card>

      <Card
        className="settings-card"
        title="新建笔记与上传文档"
        extra={
          onUploadDocument ? (
            <label style={{ cursor: "pointer" }}>
              <input
                type="file"
                accept=".md,.txt,.pdf,.json,.yaml,.yml,.cs,.ts,.tsx,.js,.py"
                style={{ display: "none" }}
                onChange={e => void handleFileSelect(e)}
              />
              <Button size="small" icon={<Upload size={13} />} style={{ pointerEvents: "none" }}>
                上传文档（MD/TXT/PDF/代码）
              </Button>
            </label>
          ) : null
        }
      >
        <div className="settings-list">
          <div className="settings-row">
            <Text type="secondary">笔记标题</Text>
            <Input style={{ width: 320 }} placeholder="例如 服务器维护手册" value={noteTitle} onChange={e => setNoteTitle(e.target.value)} />
          </div>
          <div className="settings-row">
            <Text type="secondary">标签（逗号分隔）</Text>
            <Input style={{ width: 320 }} placeholder="例如 运维, 服务器" value={noteTags} onChange={e => setNoteTags(e.target.value)} />
          </div>
          <div className="settings-field-group">
            <Text type="secondary">Markdown 正文</Text>
            <Input.TextArea
              rows={4}
              placeholder="支持 Markdown 标题分段（# / ##），会自动按段落切片索引…"
              value={noteContent}
              onChange={e => setNoteContent(e.target.value)}
            />
          </div>
          <div style={{ display: "flex", justifyContent: "flex-end" }}>
            <Button
              type="primary"
              icon={<Plus size={13} />}
              loading={busy}
              disabled={!noteTitle.trim() || !noteContent.trim()}
              onClick={() => void handleAddNote()}
            >
              保存笔记
            </Button>
          </div>

          <Divider style={{ margin: "10px 0" }} />

          <div className="settings-row">
            <Text strong>已入库文档（{filteredDocuments.length}）</Text>
            <Select
              size="small"
              style={{ width: 150 }}
              value={sourceFilter}
              onChange={setSourceFilter}
              options={[
                { value: "all", label: "全部来源" },
                { value: "note", label: "手动笔记" },
                { value: "upload", label: "上传文档" },
                { value: "attachment", label: "会话附件" },
                { value: "localFolder", label: "本地目录" }
              ]}
            />
          </div>

          {filteredDocuments.length > 0 ? (
            filteredDocuments.map(doc => (
              <div key={doc.id} className="settings-row" style={{ alignItems: "flex-start" }}>
                <div className="settings-row-info" style={{ flex: 1 }}>
                  <Space size={6} wrap>
                    <Text strong>{doc.title}</Text>
                    <Tag>{doc.sourceKind}</Tag>
                    <Tag>{doc.chunkCount} 分块</Tag>
                    {doc.tags.map(tag => <Tag key={tag} color="blue">{tag}</Tag>)}
                  </Space>
                  {doc.sourceRef ? (
                    <Text type="secondary" style={{ fontSize: 12, display: "block", marginTop: 2 }}>{doc.sourceRef}</Text>
                  ) : null}
                </div>
                <Button
                  size="small"
                  danger
                  icon={<Trash2 size={13} />}
                  loading={busy}
                  onClick={() => onDeleteDocument?.(doc.id)}
                />
              </div>
            ))
          ) : (
            <Text type="secondary">暂无知识库文档。</Text>
          )}
        </div>
      </Card>
    </>
  );
}
