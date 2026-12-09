# ADR-022：移动端允许经局域网 HTTP 直连 Control Plane

- 状态：已接受
- 日期：2026-12-09
- 关联：[ADR-003](./ADR-003-react-native-mobile.md)、[ADR-010](./ADR-010-control-plane-device-node.md)
- 决策：移动端 Control Plane 地址除 HTTPS 和回环 HTTP 外，额外允许 RFC1918 私网 IPv4 字面量（`10/8`、`172.16/12`、`192.168/16`）的 HTTP；公网地址仍必须 HTTPS。所有 `http://` 地址（含回环）都在 `normalizeMobileApiBaseUrl` 解析 URL 之前对原始字符串判定：authority 必须整段等于 `localhost`、`127.0.0.1`、`[::1]` 或严格点分四段私网 IPv4，可带 1–65535 端口，不依赖 `URL.hostname`。Android 通过 `network_security_config.xml` 在系统层放开明文（不信任用户证书），Mac 端通过 `appsettings.local.json` 的 Kestrel 端点让内置后端监听 `0.0.0.0:5004`，后端和 Desktop 不改代码。
- 原因：Mac 打包版 Desktop 的内置后端只监听回环 HTTP，个人使用场景没有 HTTPS 域名；RN 0.87 的 Gradle 插件在 `finalizeDsl` 中把 release 的 `usesCleartextTraffic` 占位符强制写成 `false`，网络安全配置又不支持按 IP 段放行，所以系统层整体放开，范围由 JS 策略把关；RN 的正则版 `URL` 与 Node 的 WHATWG `URL`、OkHttp 解析不一致（如 `http://:@localhost:@evil.com` 在 RN 下 hostname 是 `localhost`，实际连 `evil.com`），故判定只看原始字符串。
- 后果：同一 Wi-Fi 下手机可用 `http://<Mac 局域网 IP>:5004` 配对和使用；配对码、令牌和会话内容在局域网明文传输，链路上的一方可以读取或重定向请求（客户端不拦截重定向），这是“仅限可信家庭网络”取舍的一部分；`0.0.0.0` 是 Mac 的所有 IPv4 网卡，换网络后依然监听，各端点的保护方式（匿名、请求内凭据、Desktop/移动端/设备凭据、额外要求回环）见 [mobile.md](../clients/mobile.md#reach-the-mac-desktop-backend-over-the-lan)；手机连到使用相同私网段的其它 Wi-Fi 时，回到前台的自动刷新会把刷新凭据明文发给那个网络里占用该地址的主机，处置见同一节；Mac IP 变化需重新填写地址并重新配对；Android 系统层不再拦截明文，任何绕过 `normalizeMobileApiBaseUrl` 的新出站请求都必须自带 HTTPS 校验。
- 回退路径：
  - 使用者改用 HTTPS（如 Tailscale、Cloudflare Tunnel）：手机改填 HTTPS 地址，删掉 Mac 上 `appsettings.local.json` 里的 `Kestrel.Endpoints.Lan`，重启 Desktop；保存新地址会清掉手机凭据，所以还要在 Desktop 生成新的配对码、在手机上重新配对。隧道必须转发 WebSocket Upgrade：客户端固定走 WebSocket、跳过协商，不会回落到其它传输。
  - 仓库撤销本改动：私网 HTTP 放行、manifest 的 `networkSecurityConfig` 引用、`network_security_config.xml` 和 `check-mobile-native-config.mjs` 里对应的两条检查要一起撤，否则悬空引用会让资源链接或门禁失败；`MobileApiSession.test.ts` 里接受私网地址的用例和 `App.tsx` 里“可填局域网 HTTP 地址”的界面提示也要一起撤。
