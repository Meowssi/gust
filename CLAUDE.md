# CLAUDE.md

Gust is a fan and lighting controller, built first for Thermaltake Riing Quad and Trio controllers. It replaces Thermaltake's TT RGB PLUS, which crashes on launch. It is a Windows service (`Gust.exe --service`, LocalSystem, starts at boot) plus an unelevated tray app (`Gust.exe`). C# / .NET 10, WinForms, xUnit.

**No personal details in this public repo:** no real names, home folder paths, email addresses or per-PC device ids. Write "the owner".

**Specs, plans and review notes never go in this repo** (2026-12-07). They live in a `gust-notes` folder beside the main checkout:
- Spec: `gust-notes/specs/2026-12-04-gust-design.md`
- v2 spec: `gust-notes/specs/2026-12-05-gust-v2-design.md`
- Plan: `gust-notes/plans/2026-12-04-gust-v1.md`
- v2 piece 1 plan: `gust-notes/plans/2026-12-05-gust-v2-piece1-fan-list.md`
- AI build spec: `gust-notes/specs/2026-12-07-gust-ai-case-design.md`
- Update design: `gust-notes/specs/2026-12-07-gust-update-design.md`

Read the spec before changing behaviour.

## Pipeline (same as ListPilot's)

- **Four approval stops:**
  1. Agreed idea.
  2. Spec approved.
  3. Code plan approved.
  4. Merge, per PR.
  Between stops, work without status questions.
- **Phases:** 1 discovery, 2 spec, 3 plan, 4 build, 5 PR, 6 audit, 6.5 Ready-to-test and hand-over, 7 ship, 8 summary.
- **Builds:** in a worktree under `.claude/worktrees/`, created from `origin/master`. Use `git -C <path>` for every git call that matters.
- **PRs only.** Never push to `master`. The one exception was the bootstrap commit, approved at stop 3. Check a PR's state (`gh pr view <n> --json state,mergedAt`) before touching it.
- **Audit:** `/code-review <level> <target>`, with the level first. Fan-safety code is `high`. Then a cold read (fresh-context reader, sealed findings, cited answers, cold verify) for anything above `low`.
- **Merging:** merge only the PR numbers the owner names in that message. An earlier "go ahead" does not carry over.
- **PR bodies:** plain English, with a "Ready to test" list (one line per thing to do, boxes left unticked).
- **Chat:** short and plain, no jargon.

## Hard rules (never undo)

- **Every fail-safe path ends at 100%** (spec §8). This covers:
  - start, resume, and stale or missing temperatures;
  - a stuck or gone controller;
  - an emergency temperature;
  - a hung control loop (5 s latches 100%, 30 s exits so Windows restarts the service);
  - stop, crash, and the tray watchdog.
- **After the final fail-safe, nothing may write a lower speed.** The device queues are sealed (`Seal()`), so only Urgent 100% writes still run.
- **The controller save command (`32 53`) is sent only through `TtController.SaveAllAt100Async`** (spec §6), which refuses unless every port reads back 100%. Each controller is saved once, at install, and never again.
- **Updates install only what the owner signed** (update design). Only the owner makes the signing keys and types their passphrase (`tools\new-signing-key.ps1`, `tools\make-release.ps1`). A deliberately broken build is never signed with a real key or published.
- **Gust closes Thermaltake's app** (`TTRGBPlus`, `TTRGBPLUSGUI_V3`, `Thermaltake Tool`) and disables its scheduled task (spec §8). Uninstall re-enables that task.
- **No GPL code** (spec §4): nothing copied from OpenRGB or linux_thermaltake_riing; protocol facts only. MoshiMoshi0/TTController (MIT) may be read.
- **No features outside the spec** (spec §3): no voice, Alexa, music sync, Razer sync, telemetry or automatic update checks.
- **Cloud only in the AI build** (`-p:GustAi=true`), only with the user's own API key, only the pasted parts list, only on click (AI build spec). The standard build goes online only when the user clicks Check for updates or Update now. The service has no network code in either build. The key is never logged, never sent to the service and never written in plain text.
- **Hardware safety in tests:**
  - Never write a fan speed below 40%.
  - Before any write, `Get-Process TTRGBPlus,TTRGBPLUSGUI_V3,'Thermaltake Tool' -ErrorAction SilentlyContinue` must return nothing.
- **Admin rights:** Claude's shell is not elevated, and only the owner clicks a UAC prompt, never by any automated means.
- **Fans left alone (non-USB source not handed over) are never written, not even by a fail-safe.**
- **Floors: 30% case/graphics card, 70% pump, or the fan's own higher minimum; no normal write below them.**
- **Clock:** `SystemClock` uses `QueryUnbiasedInterruptTimePrecise`, which does not count sleep. Never switch it to `Stopwatch`; sleep would then look like a hang.
- **Log prefixes:** `[Gust]` (service), `[Gust tray]` (tray).

## Commands

```
dotnet build Gust.slnx -c Release
dotnet test Gust.slnx
dotnet run --project tools/Gust.Probe -c Release -- list
dotnet publish src/Gust -c Release -o publish
dotnet build src/Gust -c Release -p:GustAi=true
dotnet publish src/Gust -c Release -p:GustAi=true -o publish/ai
```
