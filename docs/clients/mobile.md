# Jarvis Mobile

Jarvis Mobile is a React Native 0.87 client for iOS and Android. It shares the
Control Plane Conversation, task, notification, approval and SignalR contracts
with Desktop, but owns its native WebRTC and call-audio lifecycle.

## Local setup

The repository pins Node `24.19.0` and pnpm `10.24.0`.

```sh
pnpm install --frozen-lockfile
pnpm --filter @jarvis/contracts-ts build
pnpm --filter @jarvis/realtime-agent build
pnpm --filter @jarvis/api-client-ts build
pnpm --filter @jarvis/mobile typecheck
pnpm --filter @jarvis/mobile test
pnpm --filter @jarvis/mobile bundle:android
pnpm --filter @jarvis/mobile bundle:ios
```

An Android Studio/JDK/Android SDK installation is required for
`pnpm --filter @jarvis/mobile android`. Xcode and CocoaPods are required for
`pnpm --filter @jarvis/mobile ios`. The Metro commands only validate the
JavaScript bundle and do not replace those native build or device checks.

The `main` CI workflow performs the two native compile gates independently:

```sh
cd src/clients/mobile/android
./gradlew :app:assembleDebug --no-daemon --stacktrace
./gradlew :app:assembleRelease -PreactNativeArchitectures=arm64-v8a,armeabi-v7a --no-daemon --stacktrace

cd ../ios
pod install
xcodebuild \
  -workspace JarvisMobile.xcworkspace \
  -scheme JarvisMobile \
  -configuration Debug \
  -sdk iphonesimulator \
  -destination 'generic/platform=iOS Simulator' \
  CODE_SIGNING_ALLOWED=NO \
  build
```

Android CI pins JDK 17 and verifies the hosted runner's SDK 37/Build Tools
37.0.0 before installing the pinned NDK 27.1.12297006 when absent. The iOS gate
uses the macOS 15 runner and an unsigned Simulator target. A workflow definition
or Metro bundle is not proof that these builds passed; use the corresponding
GitHub Actions run for the exact commit as the authoritative native-build
evidence.

## Pairing and endpoint configuration

1. In the Desktop app, open **设置 → 系统诊断与配对 → 移动端配对** and select
   **生成配对码**.
2. Enter the one-time code in Mobile before it expires.
3. On first launch, enter the Control Plane base URL and save it. On the same
   Wi-Fi a physical phone can use the computer's LAN address over plain HTTP,
   for example `http://192.168.1.10:5004`; HTTP is accepted only for loopback
   and private IPv4 addresses (`10.0.0.0/8`, `172.16.0.0/12`,
   `192.168.0.0/16`). Any public hostname or address must use HTTPS. The
   phone's own `127.0.0.1` is not the Desktop host; loopback HTTP is only for
   simulator/emulator development.
4. Mobile exchanges the code anonymously, stores only its rotated refresh
   credential in `react-native-keychain`, and keeps the access token in memory.
   The endpoint URL is persisted separately in the same encrypted credential
   boundary.

The pairing code is single-use and short-lived. The Desktop bearer creates it;
the mobile bearer cannot create another pairing. Each pairing creates a new
device record on the backend, and device names must be unique per user, so
Mobile sends `Jarvis Mobile <random suffix>` instead of a fixed name. The device list only returns
safe device projections. Select a Desktop device in Mobile when submitting a
`localFiles` task; Realtime client-secret bootstrap always uses the paired
Mobile device identity and does not require a Desktop device to be online.

### Install the standalone Android APK

The `android-native` CI job (runs on `main`, `workflow_dispatch`, or a PR with
the `full-matrix` label) uploads a release APK as the `jarvis-android-release`
artifact (`app-release.apk`, arm64-v8a and armeabi-v7a). It embeds the JS
bundle, so it starts without Metro. The debug artifact
`jarvis-phase9a-android-debug` still needs a running Metro server. Both are
signed with the repository's public debug keystore; this signature is for
sideloading on your own device only. The release APK installs over an existing
install only when the phone is arm64-v8a or armeabi-v7a, the installed app has
the same application ID and signature, and its versionCode is not higher than
the release APK's.

### Reach the Mac Desktop backend over the LAN

The packaged Mac Desktop starts its bundled backend on `http://127.0.0.1:5004`
only. To let a phone on the same Wi-Fi reach it:

1. Add a Kestrel endpoint to
   `~/Library/Application Support/Jarvis/appsettings.local.json` (merge it into
   any existing content):

   ```json
   { "Kestrel": { "Endpoints": { "Lan": { "Url": "http://0.0.0.0:5004" } } } }
   ```

   The Kestrel endpoint overrides the backend's `--urls` loopback binding;
   `0.0.0.0` still includes loopback, so Desktop keeps working.
2. Restart Desktop.
3. Allow the Jarvis backend through the macOS firewall when prompted (or in
   **System Settings → Network → Firewall**).
4. In Mobile, save `http://<Mac LAN IP>:5004` and pair with a fresh Desktop
   pairing code.

Reserve a fixed IP for the Mac in the router. If the Mac's IP changes, enter
the new address in Mobile and pair again (saving an address clears the stored
credential). The pairing code, tokens and conversation content travel
unencrypted on the LAN, so use this only on a trusted home network; use an
HTTPS endpoint anywhere else.

`0.0.0.0` means every IPv4 interface on the Mac, and the binding stays active
after the Mac joins another network; whether that network can reach port 5004
depends on its routing and on the macOS firewall. Before taking the Mac to an
untrusted network, remove `Kestrel.Endpoints.Lan` and restart Desktop, or block
incoming connections in the macOS firewall.

What protects each part of the backend once it listens on the LAN:

- No credential at all: `GET /api/v1/phase0/health` (always returns ready) and
  `GET /openapi/v1.json` (the API shape, no data).
- Credential carried in the request body or query: pairing-code exchange (an
  unexpired, unused one-time code), mobile session refresh (session ID plus
  refresh token), and the email OAuth callback (a valid `state`).
- Every other business endpoint and both SignalR hubs require the Desktop
  credential, a mobile access token or a device credential. The `LocalOnly`
  policy (for example issuing a pairing code) checks only for the Desktop
  credential, not where the request comes from.
- `/api/v1/diagnostics`, `/health/live` and `/health/ready` additionally
  require a loopback caller on top of authentication.

**Phone on another network.** If the phone joins a different Wi-Fi that uses
the same private address range, Mobile refreshes its session when it returns to
the foreground (`MobileLifecycleController.enterForeground`), so the refresh
token is sent in plain text to whichever host on that network holds the same IP
and port. This is part of the trusted-network trade-off. What you can do today:

- Before joining an untrusted network, tap **注销并撤销 Mobile 会话** while
  the phone is still on the home network, then pair again with a new Desktop
  code when back. Revoking on the backend needs the phone's session to still
  authenticate: a 401/404 from the revoke call only clears the local
  credential, so once the phone's credential is invalid or already cleared
  (for example after a 401 on a refresh elsewhere) that session can no longer
  be revoked from the phone. Saving a different Control Plane address, or
  pairing again, also leaves the old session alive on the backend.
- A leaked refresh token stays usable for up to 30 days
  (`MobileSession:RefreshTokenLifetimeMs`) or until it is used once: each
  refresh replaces it, and whoever refreshes gets a new 30-day token. It is
  only useful to someone who can reach the Mac on port 5004; removing
  `Kestrel.Endpoints.Lan` from `appsettings.local.json` (then restarting
  Desktop) or blocking inbound connections in the macOS firewall cuts that off.
- Desktop currently has no screen to list or revoke mobile sessions or disable
  mobile devices; revocation is only available from the phone.

See [ADR-022](../adr/ADR-022-mobile-lan-http-control-plane.md).

## Voice, text and recovery

Mobile sends the ephemeral Realtime client secret to the HTTPS WebRTC endpoint
returned by the Control Plane through the app-owned
`ReactNativeWebRTCTransport`. It never ships a standard OpenAI key, stores raw
audio, or proxies audio through C#. The native adapter requests microphone
permission, starts/stops the cross-platform `react-native-incall-manager`
call-audio session and applies speaker/system policy through its native API.
The UI shows that requested policy separately from the observed route. Only
native headset/noisy events or the wired-headset query update observed state;
when the platform does not expose a reliable route (including Bluetooth or the
iOS auto-route limitation), the UI intentionally shows `unknown` rather than
claiming the policy was applied. AppState transitions close the microphone,
Realtime transport and SignalR connection when leaving the foreground.

Typed messages and microphone input share a conversation and the backend Agent's
task, memory, and email tools. Keyboard input uses `POST /api/v1/conversations/{conversationId}/turns/text`
even while voice is connected. Each final microphone transcript goes to
`POST /api/v1/conversations/{conversationId}/turns/voice` with its original audio item ID.
The screen shows the acknowledgement and the full result. During an active voice
session, Realtime speaks the acknowledgement and a short notice when the backend
has posted the result to the conversation. Background progress stays on screen.
A failed or cancelled task gets a short notice reflecting its outcome. Ordinary
conversation and clarification questions can be spoken directly. If the user
closes voice during a query, the backend saves the result in the original
conversation. [Voice turn architecture](../adr/ADR-012-backend-agent-voice-turns.md)

## Self-service mailbox onboarding (Outlook / Gmail)

Mobile exposes an **邮箱接入（Outlook / Gmail）** section backed by the Control Plane OAuth2 PKCE
endpoints (`GET /api/v1/email/accounts`, `POST /api/v1/email/oauth/{provider}/start`, and
`DELETE /api/v1/email/accounts/{provider}`). Tapping **连接 Outlook** or **连接 Gmail** opens the
system browser via `Linking.openURL`; the Control Plane validates the one-time PKCE state and
required mail-read scope (`Mail.Read` / `gmail.readonly`), encrypts the refresh token at rest via
ASP.NET Core Data Protection, and offers a `jarvis://email-connected` return link while Mobile
automatically refreshes mailbox connection status on returning to the foreground. No mailbox
secrets or OAuth client secrets are ever shipped to or persisted on Mobile.

Mobile also exposes scheduled important-email monitoring controls (`GET /api/v1/email/monitor`,
`PUT /api/v1/email/monitor`, `POST /api/v1/email/monitor/run-now`) so users can pause/resume
periodic checks or trigger an immediate scan; important-email alerts (`email.important`) flow
through the durable Notification + SignalR Outbox feed.

SignalR is a foreground hint only. On initial foreground and reconnect, Mobile
pulls unread notifications, all non-terminal tasks and pending approvals over
HTTP. Event IDs and entity versions are deduplicated. The task, notification
and approval sections expose cancellation, read/dismiss, approve-once and deny
actions explicitly.

## Safety gates

```sh
pnpm check:mobile-native-config -- --require-bundles
pnpm check:secrets
pnpm test:secret-scan
```

The mobile gate checks pinned dependencies, React Native package conditions,
native microphone/network permissions, the cleartext policy (the manifest must
not hard-code `usesCleartextTraffic="true"`, must reference
`@xml/network_security_config`, and that config must not trust user-installed
certificates), the custom
transport boundary, source/bundle key patterns, and forbidden browser
transport/global registration or Node built-ins. The SDK's shared export may
contain an unused browser transport symbol in the vendor bundle; the gate
rejects invocation/global registration, while Mobile always injects its own
transport.

Android permits cleartext at the system level through the network security
config, because the platform cannot scope it to IP ranges. The real boundary is
`normalizeMobileApiBaseUrl`: HTTPS everywhere, HTTP only for loopback and
private IPv4 literals. Other outbound calls (Realtime WebRTC endpoint, mailbox
OAuth URL) keep their own HTTPS checks.

Native Gradle/Xcode compilation is proven for commit
`957c3882a2734a70e905ce4db21d8602a71ba894` by
[GitHub Actions CI #14](https://github.com/HoboCY/Jarvis/actions/runs/33040068363):
the Android debug APK and unsigned iOS Simulator app both built and were
uploaded as workflow artifacts. Physical-device audio routing and a real
OpenAI account remain separate live gates. `react-native-incall-manager` has a
known iOS audio-session singleton interaction with `react-native-webrtc`; iOS
route selection is limited to its auto policy until that native integration is
validated. Metro bundles, Simulator compilation and fake native-boundary tests
are not substitutes for those checks.
