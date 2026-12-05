# Jarvis Mobile

Jarvis Mobile is a React Native 0.87 client for iOS and Android. It shares the
Control Plane Conversation, task, notification, approval and SignalR contracts
with Desktop, but owns its native WebRTC and call-audio lifecycle.

## Local setup

The repository pins Node `24.19.0` and pnpm `10.24.0`.

```sh
pnpm install --frozen-lockfile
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

1. In the Desktop app, open **Mobile 配对** and select **生成手机配对码**.
2. Enter the one-time code in Mobile before it expires.
3. On first launch, enter the Control Plane base URL and save it. A physical
   phone must use a reachable HTTPS hostname or address; the phone's own
   `127.0.0.1` is not the Desktop host. Loopback HTTP is accepted only for
   simulator/emulator development.
4. Mobile exchanges the code anonymously, stores only its rotated refresh
   credential in `react-native-keychain`, and keeps the access token in memory.
   The endpoint URL is persisted separately in the same encrypted credential
   boundary.

The pairing code is single-use and short-lived. The Desktop bearer creates it;
the mobile bearer cannot create another pairing. The device list only returns
safe device projections. Select a Desktop device in Mobile when submitting a
`localFiles` task; Realtime client-secret bootstrap always uses the paired
Mobile device identity and does not require a Desktop device to be online.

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
native microphone/network permissions, HTTPS/cleartext policy, the custom
transport boundary, source/bundle key patterns, and forbidden browser
transport/global registration or Node built-ins. The SDK's shared export may
contain an unused browser transport symbol in the vendor bundle; the gate
rejects invocation/global registration, while Mobile always injects its own
transport.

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
