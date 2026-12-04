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
  FolderOpen,
  Mail,
  Mic,
  Palette,
  Plus,
  RefreshCw,
  Smartphone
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

export type SettingsTab = "email" | "workspace" | "appearance" | "voice" | "system";
export type ThemePreference = "dark" | "light" | "system";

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
  { key: "workspace", label: "工作区与权限", icon: FolderOpen },
  { key: "appearance", label: "外观与主题", icon: Palette },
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

            {activeTab === "workspace" ? (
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
            ) : null}

            {activeTab === "appearance" ? (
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
