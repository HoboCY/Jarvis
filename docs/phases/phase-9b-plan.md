# Phase 9B — Desktop live acceptance

## 2026-11-30 follow-up

PR #8 merged into `main` at `61ec3ef` on September 28. The Codex 0.154.0 follow-up uses the same source branch and a new draft PR. [PR #8](https://github.com/HoboCY/Jarvis/pull/8)

The packaged macOS desktop passed the targeted gap run on November 30. It delegated one task, resumed it after a Device Node restart, read the revision-pinned attachment after the user's answer, caught up over SignalR, rotated Realtime, quit normally, and continued in the original conversation after a cold start. The full A–J run uses a separately authenticated frozen build. H still requires verification of native write isolation. [Acceptance report](./phase-9b-live-acceptance-report.md)

## 2026-09-27 checkpoint (Codex 0.154.0)

- 固定 Codex `0.154.0` 未变；保留的 targeted auth 未新登录、未清理，安全状态为 `RESOLVED_NO_REUSABLE_CREDENTIAL_EXPOSURE`。9 月 27 日记录时，PR #8 仍为草稿。
- controlled harness 已先通过真实 UI 写入 primer source message，再由受控 fixture 引用；source exact guard 保留。该受控路径不证明自然单 turn 会自动关联 source。Run `c8f39b90-c1d0-4786-8c7c-9995fb4f0ad1` 为 `SCENARIO_FAILED` / `task-completion`（restart 1）；随后 `8e924223-53cd-41d1-b7ff-c07712089067` 为 `TASK_ORIGIN_INVALID` / `task-input`（restart 0）。后者无诊断，不能归因。
- 此前包 Run `e323c495-b418-4143-83f2-1b856cbd1092` 为 `FAIL` / `FIXTURE_INVALID` / `task-completion`：task/execution `succeeded`、input `answered`、error `absent`；starting/started 各 2、completed 1、failed 0；restart 1、`signalrPaused=true`、`cleanup=true`、`normalQuitCompleted=false`。计数按对应事件统计，未按 continuation 区分；不能据此判为重复，也不能单独确认仅一次 continuation。失败前 `validateCompleted` 已通过 same Task/Execution/Thread、显式答案、按 `ContinuationInputId` 筛出的恰好一对 continuation audit，以及 alpha 持久化回答校验；随后 `fixtureValue`/`result.includes` 检查失败。具体 fixture/result 分支仍待安全诊断定位，后续 gaps 未运行。
- 最新 Run `f3f5d1cb-378b-4f3a-b849-3331046a0efb` 为 `FAIL` / `TIMEOUT` / `task-input`：Realtime `connected`；UI/DB task、execution、input、approval 均为 0，IPC start/success/error 均为 0；messageCount 4，最后消息为 `assistant` / `text` / `completed`；restart 0、`cleanup=true`。该次未触发 fixture 分类；IPC 计数为 0 不能归因 Provider 未发 tool。
- 离线产品诊断新增 completion 8 字段及 origin 8 值枚举；worker tests 38/38、独立 test 命令 exit 0（count parser 失败，未记录独立数量）、lint、diff、scoped scan（0 findings）通过，独立 review PASS。DeviceNode continuation guard 严格校验 `deprecationNotice`（`summary` 为 string，`details` 可缺省、string 或 null，拒绝额外字段）；notice 正文不持久化，unknown/request/sequence fences 保留。focused 9/9、独立 full DeviceNode exit 0（未记录数量）、Release build、format、publish 均 exit 0。
- 当前 service API 包为 51,028,512 bytes / SHA-256 `6cc691e8afb887fce70452ec805358687604f0a490b62f861993d844960a5087`，DeviceNode 包为 50,929,632 bytes / SHA-256 `5fc48bd1f390a0b941c8897fcf4ebd13c8ff65bbdd9c7bc3e464feff4dfee607`；manifest binding 通过，未记录 manifest hash。既有 Desktop 包未变：139,911,930 bytes / SHA-256 `ba0d8b9b88dd4d6e22a613c40a4bc2eb003ab136709125f10da2827665130e0e`。
- Native pending interaction 仍为 `BLOCKED_CODEX_PROTOCOL_LIMITATION` / `CODEX_PENDING_INTERACTION_NOT_RESUMABLE`；H/J 为 `UNVERIFIED`。24 项 dummy-environment native checks 不等同产品三变量 H 验收。normal quit、rotation、SignalR catch-up、Conversation restore 和完整 A–J 尚未验收。本次仅更新文档并做 diff check；未发起 live/provider/auth 操作，也未 commit/push。受限只读 `dynamicTools` 实验接口方案待用户决定；当前未实施、未放宽 gates、未重复 live。

## Previous checkpoint — 2026-09-27 (pinned Codex 0.146.0 historical)

Work remains on the existing branch at HEAD `1c195989728da5bfadd3bfcbf8936dec5a0f6eb5`; PR #8 is Draft/Open/unmerged. This turn created no commit or push, no new PR, no merge, and no Phase 9C work.

Offline gates: .NET 383/383; current Desktop headless 298/298 with zero skips; typecheck and lint pass; product/interactive/evidence/live contracts pass 82/82. The frontend startup fix was covered by a bounded-timeout regression that first failed and then passed; independent review found no issues. The product helper change passed 31 tests covering task-scoped database reads, multi-task metadata, and a hidden-observation UI scalar; it adds no product API or schema. The new macOS ARM64 ZIP containing the frontend fix passed installation, startup, persistence restart, and all packaging gates; hashes for all nine immutable files matched. Public artifact `Jarvis-darwin-arm64-0.1.0.zip` has SHA-256 `05f9bdb7295f951eadcf7896c9f57e054e1aa7d78470405f729de8dba5634d36`; the manifest is mode 600 and the package is unsigned-test.

The first six targeted attempts failed and their owned run directories were cleaned. Attempt seven used the new package and retained authentication, and ended `FAIL` / `LIVE_PARTIAL` / `TIMEOUT`. Safe evidence is `product-targeted-gaps-f4e2f95c-4965-4fe6-8295-43c9f1ce66b6.json`: `failureStage=task-input`, Realtime was `connected`, Device Node restarts were 0, `cleaned=true`, and `normalQuitCompleted=false`; one conversation and one Realtime connection were actually observed. Remaining automation counts are configured defaults, not actual calls or usage. Realtime startup passed after its fix. The 120-second acceptance predicate required both database task count 1 and UI input `pending` in the same poll; they never co-occurred. The bounded investigation is complete and establishes only that the predicate was unmet. Cleanup deleted the database, so the underlying runtime task/input cause remains unknown; this does not prove the Provider emitted no input. Node restart, continuation, rotation, normal quit, SignalR, and cold restore remain unverified. Do not blindly retry live in this attempt; any further diagnostic should use only last metadata counts and fixed states, without raw data.

The current authentication was retained; no repeat login is needed for targeted testing. We did not read or directly display authentication contents; only official authentication status was checked. The trusted launcher read the required AzureOpenAI and DeepSeek fields into trusted memory for use; their values were not output, summarized, hashed, logged, copied, or committed. Security status is `RESOLVED_NO_REUSABLE_CREDENTIAL_EXPOSURE`. On Codex `0.146.0`, the isolated H check detected a write outside the allowed root. The check stopped with `OBSERVED_STOP`. Only the owned fixture was affected, all owned resources were cleaned up, and H/J remained blocked. Symlink, `.env`, and network checks remain unverified. Authentication and Provider state were not affected. All six final A–J controller review fixes are complete in the final two controller files; source SHA is `4a877c266b7c4d37d28600994754a3ed5b3a81f6c8d157094fb4624843231304`, test SHA is `a5a868ca583a0176e8e7401976260ddf12d9dae76464f265ccf263f3e5c257b8`, and 19 tests pass. Independent review completed with no findings; independent verification passed 19/19 with zero failures or skips. The two-file ESLint `--check` scan found no issues, diff was 0, and hashes matched before and after verification. The offline controller sources are frozen; this does not freeze the final candidate or final build, nor does it establish live readiness. H/J remain blocked; independent verification is complete and awaits the root's final notice. Final fresh login has not started.

A source review and an unauthenticated smoke test on Codex `0.146.0` did not establish root-only enforcement. The targeted probe passed 1/1. A separate check exited 134 before its assertions, and a later smoke recorded `SANDBOX_INITIALIZATION_DENIED` without raw stderr. Independent review rejected the candidate wrapper. The targeted login was preserved and test-owned resources were cleaned up. The private smoke evidence was recorded under `phase9b-outer-intersection-7yTq85`. H/J remained blocked pending a revised baseline or upstream fix.

The new failure-only `taskInputObservation` records only five bounded counts (0–128), one `messageCount` (0–1,000,000), and five fixed enums; it emits no IDs, text, raw errors, authentication, or Provider data. Source SHA `ca989e232c13659a12a1a9cf398ab41457df15e3118364759f7bd3e047b88747` and test SHA `0aa16e4e2a6bf2fc7f989552107402e70be71cb70de17a2319da9974f13c6977` were independently verified: 32/32 tests pass, both-file syntax checks, targeted lint, explicit two-file secret scan, and diff check pass; independent review found no findings. Attempt seven remains the task-input TIMEOUT described above; these offline results do not change that live result or prior offline gate totals.

The read-only durable-continuation experiment PASS does not prove native pending-interaction resumption after restart. The earlier full run `dd8ab0c5-c3d3-42b0-922d-dd37560e1f66` at old HEAD `1c195989728da5bfadd3bfcbf8936dec5a0f6eb5` remains historical evidence (9 PASS / 1 BLOCKED / 0 FAIL, `LIVE_PARTIAL`) and does not transfer to the current candidate.

## Previous checkpoint — 2026-09-26 (historical)

The user accepted the durable-continuation protocol scheme as PASS. The raw
experiment status is `EXPERIMENT_PASS`, mode `DURABLE_CONTINUATION_EXPERIMENT`,
using pinned Codex `0.146.0`, run `6e939b66-f89d-4b8b-9fc2-6a1a89fbc2e4`.
After restart, the persistent controlled pending-question cache was read back;
the same Thread continued on a distinct new Turn. Task, restart, answer, and
continuation counts were each 1; the real Turn completed and the response was
accepted. `durableRecordVerified`, `permissionProfileConfirmed`, and
`historySafe` were true, while native `matchingPendingInput` was false and
`historyClassification` was `MISSING_PENDING_INPUT`. Cleanup completed, the
owned process group was gone, and no forced kill was needed.

The Node 24.19 offline suite passed 156/156 with no failures or skips; lint,
syntax, diff check, and independent review passed. Experiment source SHA
`3b472f6325995337d140d83cc0020436653735903e04f237bc3903cba444e035` and test
SHA `4a221c24aca942d06dc121559a9dc9a157e725a89fd9e4c312456a86dc388f63` bind
the modified local worktree, not PR #8's frozen HEAD.

The preceding paragraphs record the protocol-scheme experiment only. Product
integration had since been implemented; see the offline checkpoint recorded
below. No candidate-specific targeted A–J result or complete A–J acceptance
has a PASS result. The prior
full run `dd8ab0c5-c3d3-42b0-922d-dd37560e1f66` remains 9 PASS / 1 BLOCKED / 0
FAIL with `LIVE_PARTIAL`; the raw experiment's `originalIGatePassed=false`
remains unchanged. Security status is `RESOLVED_NO_REUSABLE_CREDENTIAL_EXPOSURE`;
authentication was retained and no new login was started. PR #8 remains
Draft/Open/unmerged; no new PR or Phase 9C work is included.

### Product integration and offline checkpoint — 2026-09-26

Durable continuation is integrated using the existing `TaskUserInputRequest` and event audit; it adds no table or migration. Recovery preserves the Task, Execution, and Thread and permits one new Turn only from a confirmed answer plus complete, safe read-only history. Reissued requests, uncertain native starts, cancellation, and lease loss remain fail-closed. Pinned Codex `0.146.0` initialization opts out of exactly `remoteControl/status/changed`, `mcpServer/startupStatus/updated`, and `thread/goal/cleared`.

Offline gates are green: Release build has 0 warnings/errors; .NET tests 383/383; format passes; 13 NuGet projects have no reported vulnerabilities. API tests pass 89/89 and DeviceNode tests 68/68 (157/157 total); eight named offline E2E scenarios pass. The two generated OpenAPI files are byte-identical. Node 24 headless tests 297/297, typecheck, build, and renderer passed at the earlier checkpoint; Phase 9B JavaScript passes 174/174 overall, targeted checks 18/18, and lint. macOS ARM64 service publish and Desktop app/ZIP/ASAR creation pass.

The corrected TMPDIR/profile installed-app smoke still produced no renderer ready marker within 20 seconds while the process remained alive. A valid main-thread sample from its owned PID contained sanitized `SecItemAdd` and `SecKeychainItemCreateFromContent` frames followed by Mach IPC waits; the native-load/addon category was false. This locates activity at macOS Keychain item creation/IPC, consistent with test-bearer persistence, but does not identify the exact JavaScript caller or prove a visible authorization dialog or the startup root cause. Earlier invalid Inspector, parser, and path-layout diagnostics are excluded from product evidence. No product fix was made. The source-secret gate and two-controller scan both PASS.

The targeted controller freeze source SHA is `99263439b10a36835792e45db36805107b6170feaf998f3f2276ee325f612750`; test SHA is `f0f62027230a285a518bdb71c314ff39e3b27ba4b2a22ee8bc9a9f46fbf86ea8`. HEAD `1c195989728da5bfadd3bfcbf8936dec5a0f6eb5` remains the old baseline and local changes are uncommitted; PR #8 is Draft/Open/unmerged.

No new Provider call, Codex native/live acceptance run, or login was started at that checkpoint; retained authentication status was checked earlier in the turn. There was no new targeted or full A–J PASS, and the raw experiment's `originalIGatePassed=false` remained. Security status remained `RESOLVED_NO_REUSABLE_CREDENTIAL_EXPOSURE`. The smoke sample did not establish the exact caller or a visible authorization dialog; the later package and startup results are recorded in the current checkpoint above.

## Phase 9B-R resumption — 2026-09-10 (historical checkpoint)

The controlling specification is PR #8 comment `5567414121`, with the user's
2026-09-10 security confirmation and execution-order clarification. Work remains
on `codex/phase9b-desktop-golden-path`; the verified starting HEAD is
`243d6db220ff2b00bcde4fc32df762d8cc7076f5`, based on
`5df7533141107585cfbaa90a9c40d78a7b0b959a`. PR #8 remains Draft and must not be
merged; no new PR or Phase 9C work is authorized.

Security remediation is `RESOLVED_NO_REUSABLE_CREDENTIAL_EXPOSURE`, based on the
user's explicit non-secret confirmation. The historical UI-output incident stays
recorded. There is no established Provider API Key exposure and no provider-key
rotation requirement. No exposed value or derived representation is reproduced.

Execution order:

1. Enforce restricted automation output and prove it with offline contracts.
2. Repair normal Realtime quit, safe automatic live rotation, SignalR reconnect
   HTTP catch-up, and selected-Conversation restoration before auto-connect.
3. Probe the pinned Codex `0.146.0` restart protocol and implement only proven
   recovery behavior, with bounded fail-closed handling where unsupported.
4. Complete offline regression, actual macOS packaging, and publish checks.
5. Only after the offline gates pass, execute a new isolated targeted gap run,
   freeze the candidate, and run the complete A–J acceptance from that exact SHA.

The final controller must bind the three launched package trees (Desktop, API,
Device Node), the controller sources including the native write check, and the frozen SHA in an
owner-only build manifest created after rebuilding from the clean candidate.
Recheck these identities before launching and after the run. Reject credential
filenames and links outside the package roots before reading package contents.
Final evidence distinguishes COMPLETE (all ten scenarios observed) from STOPPED,
retains bounded failure codes, and records native path C as I BLOCKED with
LIVE_PARTIAL even when the other nine scenarios pass. A complete execution is
not a release PASS. Product/harness/test/config edits after full live require a
new candidate; no silent transfer of live proof is permitted.

A crashed final-login controller does not authorize another login. Keep the
one-start marker and its owned authentication directory. Continue waiting for a
still-running owned process. If it exited, silently check official login status
for that same directory: restore assignment metadata on success, retain on an
unavailable check, and clean only on explicit cancellation, clear failure, or
invalid authentication. Never remove the attempt marker to auto-retry. Report a
confirmed failure and obtain explicit direction before replacing final auth.
The completed assignment, not the initial AUTH_PENDING attempt marker, is the
authoritative successful state.

An earlier 2026-09-12 checkpoint verified independent browser authentication and
attempted the pinned native probe three times. The first two stopped before `turn/start`:
the first failed during initialization because CLI dotted permission keys were
quoted; the second rejected `remoteControl/status/changed` during thread startup.
Neither reached a pending interaction, restart, answer, or continuation, so neither
establishes an A/B/C recovery result or a native protocol limitation.
Both process groups were cleaned up. Consumed authentication environments are
not reused; intervening expired logins were removed by the login controller.

The third probe passed initialization, thread creation, and profile-ID confirmation,
then failed with `UNSUPPORTED_REQUEST` at `turn-start` after 2.74 seconds. It did
not reach restart, answer, or continuation; whether the Turn was accepted is not
established. Its process group was cleaned up. An unauthenticated control did not
reproduce that failure. The diagnostic patch now retains only the rejected message
kind and a method from the pinned schema, with `UNKNOWN` for other methods and
no payload. It preserves fail-closed acceptance and budget rules.

The startup fixes now use the product's unquoted generated permission-profile
key and the pinned `optOutNotificationMethods` capability for the unrelated
remote-control status notification. An unauthenticated check using the actual
probe transport and pinned binary passed initialization, thread creation, exact
permission-profile ID confirmation, and cleanup without starting a Turn. This
is not behavioral proof of every filesystem/network rule; that remains a native
acceptance gap. The full
live-harness contracts passed 142/142 at that checkpoint.

The latest user instruction replaces consumption/deletion of successful logins:
one new independently authenticated CODEX_HOME is retained throughout the current
targeted gap run. Browser login has no assistant-imposed deadline. AUTH_PENDING
does not trigger cleanup. Cleanup is permitted only after explicit cancellation,
clear login failure, or invalid authentication. Protocol/product failure may
rebuild owned DB, Desktop profile, allowed root, services, and evidence, but must
preserve successful authentication. The current authentication was verified with
silent official login status and assigned to targeted run
`7700aabe-9a40-41cb-8815-1b9b08f52d64`.

Four bounded native attempts used that same authentication. After resolving
two unrelated notification opt-outs and the pinned native `isOther` shape,
run `9810505e-2623-4ca5-b43f-cdac049f0d8e` reached a real pending input and one
restart. It returned C (`CODEX_PENDING_INTERACTION_NOT_RESUMABLE`) in 9.752 seconds
of recovery: the same Thread did not reissue a current-process input request and
history was unclassified. Answers and continuations remained zero; owned processes
were cleaned up and authentication retained. This bounded result is not a claim
that all Codex recovery is unsupported. Controlled answers remain alpha/beta only.

Product recovery now refuses old-process input before another Codex launch,
including an answer already committed to the original interaction. Failure ends
Task/Execution and clears pending input/notification in one transaction. There is
no automatic replay or old waiter. Device Node tests pass 81/81 and database/HTTP
recovery tests pass 3/3, including expired-but-unsettled input. Targeted run
`a2965956-c65a-4f47-8010-2fb4f4967497` on `d3489c0bef6ce1844b087d5a05daeb341bf8a22b`
passed real rotation, SignalR catch-up, restart C handling in 1.978 seconds,
automatic selection restoration, normal quit and cleanup. Its evidence remains
`LIVE_PARTIAL`. The follow-up `d1e64011-aeed-44e1-84c5-decc45665030` on
`cbffb24cb7606a291ebd60dd20a43045fb668ecb` also passed independent Desktop cancellation
in 326 ms, durable notification delivery and continuous message sequence through
rotation and automatic cold start. Full A–J has not run. The existing cancel button
has a fixed automation ID; the driver requires exactly one matching actionable button.

Further native checks proved E/F in run `7d4788d1-0411-4146-a682-e6d18c720c97`:
the real input is answered through Desktop, the same execution/thread/turn completes,
and the result contains the fixture nonce without changing the fixture. H then exposed
a separate live artifact projection gap. Its real approval and persisted file/manifest
passed in `62bb130d-e1e6-4968-b0c8-36a506a4a07f`, but the completion Outbox event omitted
artifact metadata. The fix projects only size/hash/content type, with no path or result
text; database RED/GREEN and immediate Desktop projection/replay tests cover it.
All failures remain in the report. Fix `5d91b96608a158a723d6899841e74e5deb4c8c10`
passed .NET 355/355, headless 297/297, offline E2E 152/152, static/security checks,
actual macOS service publish, Desktop packaging and the built renderer gate.
Run `a10b35b0-ad16-479d-ab78-46f9ed5edd77` then passed real H/G, immediate artifact
display, idempotent repeat decisions, rejection of approval reuse for another
pending request, automatic artifact restoration and normal quit. Its evidence is
`LIVE_PARTIAL`, with four provider requests, two Realtime connections, two Codex
tasks and no retry. Final independent review, candidate freeze, final authentication,
full A–J and CI on that same final SHA remain pending. Authentication is retained.

Path C proves bounded safe failure, not native resumption. The final I scenario must
remain BLOCKED if neither reissue nor safe continuation is supported; a passing
targeted fail-closed check must not be relabelled as full native I PASS.

The interactive runner now requires the explicit private Provider source and
disables ambient Provider overrides. Runtime configuration contains a source
path instead of Provider keys. API startup loads only the two selected keys into
memory and rejects invalid sources with a fixed error without source details.
Controlled fixtures proved real API startup, preserved local authentication,
no Provider keys in runtime JSON or output, and complete process/root cleanup.
The published API passed the same fixture checks after a fresh service build.
The designated Provider fields were then selected in trusted memory: policy and
required-key presence checks passed with only statuses and booleans emitted.
No credential contents or derived values were retained; no Provider call occurred.

The next login attempt after `f681109` ended in the private controller's
`AUTH_TIMEOUT` and runtime removal before a local success could be verified.
The controller's artificial 15-minute human-interaction deadline has now been
removed; official process completion/expiry or explicit cancellation ends the
wait. Offline fixtures passed delayed success, failure, and cancellation checks.
This is a controller correction, not proof about the official OAuth lifetime.
This historical attempt was superseded by the single retained login described above.

Each targeted attempt creates a fresh Desktop profile, database, bearer, device
identity, allowed root, owner marker, launchd labels, and run ID, while reusing the
current verified targeted authentication. Only the final frozen A–J run may require
one final fresh CODEX_HOME under the complete-run contract. Automation output remains limited
to the safe boundary below. Final authentication has a separate private retention
marker bound to the frozen candidate SHA; product failures preserve it and the
standalone protocol probe cannot consume it. No final login has started.
Automation output remains limited
to approved state fields, enums, counts, UUIDs, booleans, bounded error codes, and
SHAs; OAuth URLs, tokens, credentials, private text, generic DOM/UI dumps, full
accessibility trees, and unrestricted screenshots remain prohibited.

As of this 2026-09-10 resumption checkpoint, the prior `LIVE_PARTIAL` run remained
historical evidence only and no new live result or final candidate was claimed.
Provider boundaries, hard budgets, migration rollback limits, and exact-SHA
review/CI requirements in the specification remain in force.

Initial offline verification on the resumption baseline:

- Restricted automation and evidence contracts passed 85/85 tests; lint passed.
  Independent Standards and Spec review found no remaining P1/P2 after fixing
  the real interactive CLI service-state projection and requiring the explicit
  resolved security status for every new PASS evidence record. These are offline
  contract results, not live Desktop acceptance.
- A subsequent emitting-boundary review found that the inherited process
  supervisor could still expose a length and digest derived from arbitrary raw
  process output. No actual credential exposure was established. The process
  output projection now contains only fixed observed/suppressed booleans. The
  direct writer and bundle validator also reject generic scenario output; the
  arbitrary-output summary producer/export was removed. Full live-harness
  contracts pass 90/90 and harness lint passes. Independent follow-up review of
  the remaining evidence boundary found no P1/P2 and re-ran the focused tests
  25/25 successfully. The user's resolved incident status is unchanged.
- Added exact-name Git ignore rules for `appsettings.secrets.json` and
  `secrets.json`. Filename/index checks confirm they are ignored and neither is
  tracked or staged; the corresponding example templates remain trackable.
  The original checkout remains on its existing Phase 9A branch; shared local
  Git exclude rules now protect both worktrees without changing that branch or
  its source files. Both indexes contain zero matching secrets files, and
  example templates remain trackable. No credential content was read.
- The restricted-output checkpoint is local commit
  `40ec81c2894474c4783cfd62f5bae6080c5ea6b7`; it is not a frozen live candidate.
- Desktop normal quit now waits for nonce-bound renderer acknowledgement and
  trusted bounded Main compensation; immutable terminal intents survive retries
  for every confirmed session. Rotation is single-flight and keeps the production
  50-minute default. Validated live controls operate the real SignalR connection,
  and Main persists selected Conversation metadata before startup auto-connect.
- Follow-up review closed the lifecycle findings for confirmed-but-unactivated
  sessions, selection request versus connection binding, connection action state,
  and Conversation-scoped task snapshots. Final independent local verification
  passed Desktop unit tests 222/222 and shared Realtime-agent tests 13/13. The
  built Electron renderer scenario passed with clean stderr, all owned processes
  gone, and its fresh profile removed. Actual App coverage includes pending A
  connection followed by manual B selection and a late A result, empty B task
  state with global notifications preserved, failed B load preserving A, and
  same-A reload. Further binding and terminal races are covered by unit contracts.
  An earlier missing-observation renderer failure remains recorded without a
  proven cause. These checks do not prove authenticated backend, SignalR/WebRTC,
  or live acceptance behavior. Final independent Standards and Spec review found
  no remaining P1/P2, including the actual App surface verification gap.
- The Stage 2 checkpoint is local commit
  `90e500be047d43c78086de79ee0ae3d0f5e2af80`, not a frozen live candidate.
- A later Live J scope check found a remaining artifact-restoration P1 in
  that Stage 2 checkpoint: task projection drops manifests and startup loads
  only nonterminal tasks, so completed-task artifacts are not restored in the
  renderer. A bounded read-only manifest scan through the existing task API and
  safe renderer projection are implemented in a supplement. Partial results
  remain bounded across repeated scans and have a visible incomplete-state
  notice. The initial full unit run was 227/228, with a shutdown timing assertion
  failing under concurrent checks (its isolated 21-test suite passed). That test
  now uses a controlled monotonic clock. Independent final verification passed
  230/230 Desktop tests, typecheck, lint, build, and the actual built renderer;
  the renderer waits for the complete restored-state predicate and all owned
  processes/profile were removed. These are offline proofs only.
- A separate Gap 3/Live J check confirmed that ordinary HTTP catch-up loses a
  terminal task without artifacts while restoring its notification. There is
  no alternate App task-restoration path. Reuse the existing bounded all-status
  scan to restore read-only terminal identities/statuses separately from ongoing
  tasks, with the same Conversation binding guards. The supplement is now
  accepted offline; the earlier lifecycle proofs retain their tested scope.
- The first terminal-restoration supplement passed 233/233 unit tests, but
  independent public-seam checks found stale all-status snapshots could remove
  terminal events and mixed snapshots could put one task in both sections.
  Initial fixes passed those two cases; another controlled check still lost a
  terminal event that arrived before refresh started. The snapshot/event merge
  now preserves entity versions across both projections. Review also found an
  initial connected event could scan tasks without a Conversation while stored
  selection was loading. Unbound task queries and event projections are now
  guarded. Complete empty snapshots clear stale event-origin tasks, while partial
  scans preserve bounded known results. All 52 feed contracts and five public-seam
  snapshot/event orderings pass.
- The final actual App scenario proves automatic selection restoration without
  manual Load and HTTP-only catch-up after an offline task completion, including
  notifications and a terminal task without artifacts. Other waiting/artifact
  tasks remain; equal connection revisions do not trigger another refresh.
  Independent verification of the seven frozen Desktop files passed 241/241
  unit tests, typecheck, lint, build and the built renderer scenario (9.49 s).
  Stderr was clean; owned process groups and temporary profile were removed;
  source hashes matched before and after. Independent Standards / Spec review
  found no remaining P1/P2. This closes the Desktop offline gate only, not native
  protocol, real backend or live acceptance.
- The initial Stage 3 probe checkpoint is RED: syntax passed, but independent
  contract execution passed only 1/7. Preliminary review found incorrect pending
  history classification, request-ID de-duplication across process generations,
  insufficient authentication-directory isolation, and missing new-Turn proof.
  Its actual CLI/transport cleanup, cancellation, output and budget boundaries
  also require integration tests. These are unexecuted harness defects, not
  evidence of credential exposure or a native Codex protocol limitation. The
  probe remains blocked from authentication/execution until its fixes and
  independent review pass; no native probe or new provider call has occurred.
- The subsequent pure probe boundary checkpoint passed all 11 tests and lint
  independently. Three later guard findings (duplicate continuation audit,
  additional history Turns, and resolved-notification generation) are now
  closed in a narrow independent review. The earlier complete-flow checkpoint
  was RED at 13/14 tests, with three lint errors and an unfinished CLI. Its fake
  completion and parser used an obsolete flat shape instead of the pinned
  nested `turn/completed` shape; status loss caused the observed failure.
- The typed-notification/history supplement passed all 14 tests and lint in an
  independent frozen-source run. It uses the pinned nested completion shape,
  handles normal notifications, and checks both strict history argument shapes
  with controlled options and flags. Its lifecycle review remains open.
  Separate real Node process fixtures reproduced two cleanup defects: signal
  exit was reported as failure, and an exited leader with a surviving descendant
  was falsely reported as a removed process group. The fixtures were cleaned up;
  they used no Codex authentication or provider. CLI cancellation, bounded writes,
  delayed reissue arbitration and complete process-group cleanup must pass before
  native execution. Synthetic history does not prove native recovery support.
  A callback-stalled fake transport also reproduced unbounded writes and
  unhandled response rejection on abort, fatal input, or close. The native
  `serverRequest/resolved` notification must be connected to the typed current
  process registry; pure registry tests alone do not establish that transport
  behavior. Completion item classification and completion-failure evidence remain
  part of this lifecycle gate.
  The write/cleanup supplement passed 20/20 contracts and lint independently,
  but remains unaccepted: fake children used static PIDs which could direct
  cleanup signals at an unowned host group. That version is not being rerun;
  there is no evidence of an actual unrelated termination or credential exposure.
  Fake lifecycle control must be isolated from production owned-group control.
  A separate real Node pipe check also confirmed successful write callbacks use
  null, which the probe incorrectly rejected. That owned child and fresh temporary
  directory were removed. A real owned Node JSONL round trip must validate the fix.
  The first stalled-write RED produced no statistics within the wrapper's
  120-second observation window, so its pass/fail counts are unknown. The next
  frozen correction independently passed 22/22, lint and source-hash checks.
  Injected spawn has no ambient group authority by default; real pipe/cleanup
  tests use owned Node children. Supplemental independent review closed both P1s
  and the Windows boundary P2.
  The next typed-item/resolved-notification slice first produced RED at 22/25,
  then passed 29/29 and lint independently with unchanged source hashes.
  Review found that an input followed by a fatal message in one stdout batch
  could cross the restart boundary, and that item envelopes were not checked
  against the current request's thread/turn. A separate public history check
  also reproduced safe-continuation approval for an explicitly incomplete
  items view. The corrected frozen slice passed 31/31 independently (1.17 s),
  lint, ownership checks and matching pre/post source hashes. Independent review
  closed all three findings. Normal native completion summaries remain legal
  and are distinct from incomplete recovery history. The fatal-flow regression
  directly asserts zero restarts and answers; continuation exclusion follows
  from exiting before the second process, not a separate count assertion.
  The CLI/decision supplement passed 40/40 in the worker's direct Node test
  invocation (21.02 s); its initial RED statistics are unknown. The complete
  `pnpm test:phase9b-live-contract` invocation then failed independently at
  105/130 (25 failures, 5.54 s), with all reported failure stack locations in
  the probe tests. Eng live lint passed (1.96 s), and all five frozen source
  hashes matched before and after. A later worker correction passed 47/47
  directly and 137/137 through `pnpm exec` with serial execution; the normal
  package-script entry still produced 104 passes, 32 failures and one cancellation.
  Those two entry points do not isolate concurrency. A metadata-only root check,
  exiting before test execution, confirmed that `pnpm run` expands PATH beyond
  the probe's 1024-character environment limit and produces INVALID_ENVIRONMENT;
  direct Node does not. The test process must explicitly bound its environment
  while preserving the production restriction. No PATH contents were emitted,
  and no authentication/native gate was enabled by the check.
  The test-only correction then passed 137/137 through the normal package entry
  in the worker run. Its independent full-suite result remains UNVERIFIED because
  the invocation did not return recoverable completion metadata; the independent
  five-file hashes, Eng lint and both syntax checks passed. Review narrowed the
  remaining work to confirmed continuation counts after a same-batch reissue,
  completed-with-error handling in B, and a real child-spawn/group-absence
  handshake for CLI signal tests. The final correction produced RED at 0/2 and
  then GREEN at 2/2. Root independently ran the normal package entry: 139/139
  passed in 70.56 s, with zero failures, cancellations or skips. Eng lint passed
  in 2.35 s, both syntax checks passed, and all five frozen files matched after
  execution. Independent review closed the three remaining findings. Both real
  Node CLI signal tests wait for a dynamic spawn handshake and independently
  verify that the captured owned process group is gone.
  Review also found lost terminal facts during first-process stop, ignored late
  reissues before continuation, resolved requests incorrectly classified as C,
  inaccurate continuation completion/count evidence, and a mismatch between the
  fixed task instruction and its validator. At that earlier checkpoint, the CLI
  signal test covered SIGTERM through an injected cleanup function and did not
  establish the actual probe finally/owned-lifecycle chain; SIGINT had code
  wiring evidence only. These
  findings were closed by the final offline contracts and review. Native
  protocol support remains unverified until the controlled real probe runs.
  Login requires private capture and separate fresh environments for the probe,
  targeted run, and final run.
- Locked .NET restore, tool restore, frozen pnpm install, and the pinned Codex
  schema/canonical checks passed. Node `24.19.0` and Codex `0.146.0` were obtained
  in a new tool-only directory and checked against their published/pinned hashes.
- The npm audit found current high-severity advisories in `extract-zip` and
  `js-yaml`; this gate has not passed. Fixes must not add audit suppressions.
- A filename-rule audit found service publish staging does not explicitly exclude
  local secrets or generated Production configuration. Exclusion and final
  output-inventory checks must pass before publishing. No actual secret/config
  contents were read and no exposure is established. Desktop ASAR packaging
  already enforces an exact positive entry list; retain and exercise that gate.
- The initial NuGet CLI vulnerability command timed out, including bounded
  retries. Diagnostic request metadata showed historical package-registration
  enumeration. Re-running `dotnet list Jarvis.sln package --vulnerable
  --include-transitive --no-restore --format json` with `--configfile` pointing to
  a temporary configuration that explicitly sets the official nuget.org
  `auditSources` completed in 9.3 seconds: 13 projects, no vulnerable packages.
  The package source remained the same official source; no advisory was
  suppressed. The initial timed-out invocations remain recorded as timeouts.
  A separate comparison of all 13 restored solution projects and 112 unique
  resolved packages against the official NuGet vulnerability catalog found no
  matches. It used NuGet's `VersionRange.Satisfies` implementation and a positive
  control detected the known `System.Text.Json` `8.0.0` advisories. This supplemental
  comparison independently corroborated the successful CLI audit. The catalog
  base SHA-256 was
  `e50e838b5b651f067a8756c33e2aca03a145e36fe6161b717bdf06ea03f083dc`.
- No provider request or new authenticated live run was made by these checks.

## Scope and approved provider change

The user requested execution of the Phase 9B instructions in the ChatGPT conversation
`分析Jarvis项目`, then confirmed on 2026-09-06 that acceptance should use the existing
Azure OpenAI Realtime and DeepSeek Responses configuration. This replaces the original
official-OpenAI-only provider requirement. It does not turn missing live evidence into a pass.

The user has now supplied the exact ASP.NET Core User Secrets source privately
in this task. Only the Azure OpenAI and DeepSeek fields needed by Phase 9B may be
selected. Required fields have been selected privately as described above. The source
must not be replaced by a fallback or ambient environment values. Credential
contents must not be copied, summarized, hashed, logged, committed, or included in
arguments or evidence. The interactive harness now supplies only a source pointer;
the API selects the needed keys into memory without copying them into runtime JSON.
The database, local bearer, and Desktop profile are rebuilt per attempt. Current
targeted authentication follows the user's retention rule above.

| Component | Selected configuration | Acceptance boundary |
| --- | --- | --- |
| Realtime | Azure OpenAI, `gpt-realtime-2.1-mini`, `alloy`, `ApiKey` authentication | Real client-secret issuance and Desktop WebRTC; deployment access must be observed |
| Responses | DeepSeek, `deepseek-v4-flash` | Real synchronous create, persisted task result and notification |
| Background Responses | Unsupported by this provider | Retrieve-after-restart and provider-side cancellation are excluded, never reported PASS |
| Local executor | Codex App Server `0.146.0` | Independent home, real protocol and provider authentication, unchanged capability enforcement |

Azure's current GA endpoints are `/openai/v1/realtime/client_secrets` and
`/openai/v1/realtime/calls`. [Microsoft documentation](https://learn.microsoft.com/en-us/azure/foundry/openai/how-to/realtime-audio-webrtc).
DeepSeek's Responses interface is stateless and does not support background execution or
stored-response retrieval. [DeepSeek documentation](https://api-docs.deepseek.com/guides/responses_api/).

## Baseline

- PR [#7](https://github.com/HoboCY/Jarvis/pull/7) was merged with the expected head
  `12598a6998ca6b51c8bfac1918f8c7e6ad102143`.
- The merge commit and this branch's starting point are
  `5df7533141107585cfbaa90a9c40d78a7b0b959a`.
- Main [Run #29](https://github.com/HoboCY/Jarvis/actions/runs/33941226361) completed
  successfully for that merge commit: all ten jobs succeeded and all seven expected
  artifacts are present and unexpired, verified again on 2026-09-06.
- The summary ZIP metadata reports digest
  `2aae67b54521da2cac661d0acf940d342b1c5dcbd6224d19420b6839e1bfbaa0`.
  Its download currently returns HTTP 403. The generating job's successful status and
  inputs are available; direct inspection of the archived JSON remains unverified.
- Work uses branch `codex/phase9b-desktop-golden-path` in a separate worktree.
  The original worktree and its untracked Phase 9A result summary are preserved.

## Scenario acceptance

| Scenario | Required observable result |
| --- | --- |
| A — isolated installation | Packaged Desktop, self-contained API and Device Node installed under unique launchd labels; authenticated readiness, pairing and online heartbeat. An owner-only identity file is a test seam; production Keychain remains UNVERIFIED |
| B — Realtime | A conversation created through Desktop; typed input, actual WebRTC connection and provider session event; persisted normalized events, audio-track evidence and session rotation |
| C — delegated Responses | A real Realtime `delegate_task` call routes a nonce task to DeepSeek; exactly one terminal result and durable notification are visible in Desktop |
| D — restart and cancellation | Original background retrieve/cancel checks are unsupported. Applicable local task cancellation and completed-result persistence are recorded separately |
| E — local read task | Real Codex reads a fixed nonce fixture inside one allowed root; fixture manifest remains unchanged |
| F — user input | Actual Codex user-input request is persisted, displayed and answered through Desktop; original execution resumes without duplicate effects |
| G — deny | Actual write approval is denied through Desktop; no output file or repeated write attempt |
| H — approve once | One explicit approval permits the nonce output; repeated decisions are idempotent and the approval cannot be reused by another request |
| I — Device Node restart | A pending interaction survives a Device Node restart, preserving task/execution identity and bounded effects |
| J — cold start | After Desktop/API restart, HTTP reads reconstruct the same conversation, tasks, interactions, notifications and artifacts from persistence |

A scenario is PASS only when the real observable behavior occurs. A mock, scripted JSONL
executor, direct database write, manually fabricated provider event or API-only substitute
does not establish the Desktop live path. Hardware acoustics and human audibility remain
outside this phase even when a remote audio track is observed.

For H, the expected text payload is fixed before task creation: the run nonce encoded as
UTF-8, followed by exactly one LF line terminator. The live task receives this fixed payload
and must request permission before using the file editing tool. Acceptance compares the
actual file byte for byte with that predetermined payload and validates the persisted
artifact manifest. E keeps writeFiles, runCommands and network capabilities disabled.

## Implementation and validation

Explicit `phase9b:preflight` and `phase9b:live` commands own this workflow. Default tests,
builds and CI remain offline. Public contract tests cover configuration selection, missing
credentials without network access, endpoint validation, budgets, timeouts, strict evidence,
temporary-root ownership and cleanup. Any required product fix receives a failing regression
test at an existing public seam before the minimal implementation.

Before paid calls, validate the locked toolchain and build/test gates. Use Node `24.19.0`,
pnpm `10.24.0`, .NET SDK `10.0.100`, Electron `44.0.0`, and the pinned Codex binary with
SHA-256 `ae1d3ffe6d48aec6a4dc3f50e7eb8e0d11962485a6a9406c5a7012139383da02`.
The isolated pinned tools do not replace the user's global installations.

The local gates include locked restores, Release build/tests, format verification, dependency
audits, migration check, workspace typecheck/lint/headless/build, OpenAPI identity and Codex
schema checks, secret-scan fixtures, service-manifest contracts, the built renderer scenario,
offline E2E and the new live contracts. Run focused checks after changes; record actual
commands and results in the acceptance report.

## Runtime and evidence controls

- Use a unique owner-only temporary runtime root with fresh local bearer, safety salt,
  isolated DB, profile, Codex home, allowed files and dynamically allocated loopback ports.
- Keep provider credentials only in trusted process memory; the current user restriction
  forbids copying them into temporary production JSON. No credentials in arguments,
  plists, Renderer state, logs, evidence, or committed files.
- Do not print the generated local bearer, salt, device bootstrap credential or test nonce.
  Use a run-specific Desktop application name to isolate its safeStorage Keychain entry.
- Limit paid provider requests to 12, Realtime connections to 4, Codex tasks to 5 and retries to 2.
  Ordinary and targeted runs allow 2 delegation attempts. The frozen final A–J matrix allows 6
  for C, D, the shared E/F/I task, G and H’s two approval tasks. Stop on exhaustion. Keep both
  per-scenario and whole-run timeouts.
- Record bounded statuses, counts, durations, versions, code SHAs and Jarvis UUIDs. Hash
  only validated external provider/Codex identifiers and controlled artifacts. For arbitrary
  process output record only fixed observed/suppressed booleans, never its length or hash.
  Exclude raw prompts, transcripts, provider responses, JSONL, DBs, audio and absolute user paths.
- The optional Desktop observation entry point reads the public WebRTC receiver surface
  after connection. It records only the internal Realtime session UUID, connection state,
  and remote/live audio-track counts. Main validates the live profile and exact renderer
  sender, then atomically stores at most four records in the owned runtime root. Ordinary
  launches do not register this IPC entry point or expose its preload bridge.
- Write validated evidence and a relative-path artifact manifest atomically under ignored
  `artifacts/live/phase9b/<run-id>/`, with directory mode `0700` and file mode `0600`.
- Cleanup only owned processes, services and temporary data. Scan for known secrets without
  printing them. Cleanup failure or secret leakage prevents PASS.

## Delivery and rollback

The acceptance report distinguishes verified, unsupported, blocked and unverified scenarios.
Review the final diff independently for standards and specification fit. Push the follow-up commits to `codex/phase9b-desktop-golden-path` and open a new
draft PR into `main` with the `full-matrix` label. Keep it in draft while live acceptance is pending.
Remote CI success must refer to the final PR head SHA; live evidence remains bound to its
installed candidate SHA. Phase 9C does not begin in this task.

Harness commands, budget admission and Desktop audio observation are opt-in and require
an isolated owned run. Product fixes also affect ordinary startup, Codex completion and
cancellation, lease renewal, default device selection and approval request identity.

The `20260906075325_Phase9BApprovalRequestScope` migration changes approval uniqueness
from `(DeviceId, RequestId)` to `(DeviceId, ExecutionId, RequestId)`. Up accepts existing
rows because the old constraint is stronger. Once separate executions reuse a native
request ID, Down cannot restore the old unique index losslessly. Rollback requires a
pre-upgrade database backup or an explicit plan for conflicting data; never silently delete
user rows. Reverting binaries alone is insufficient after applying this migration.

Remove owned temporary runtime data and revert scoped code only when appropriate for the
persisted schema. Daily services, credentials and unrelated user content remain outside
the cleanup scope. The acceptance report records actual cleanup and any security failure.
