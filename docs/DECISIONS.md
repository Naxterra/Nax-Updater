# Nax-Updater decisions

Why Nax-Updater works the way it does. Newest first; every release adds its decisions here and updates [DESIGN.md](DESIGN.md). Each entry names the decision, the evidence that led to it, and what was rejected.

## 0.17.93 (2026-12-30)

**Parse leading parenthesized numeric builds as the next version component in `VersionOrder`.** Applications such as Zoom Workplace publish builds within the same release using parenthesized build numbers (`7.3.0 (55563)` in the Uninstall registry and `7.3.0 (55624)` in WinGet `Zoom.Zoom.EXE`), while their installed executable PE metadata uses the dotted 4-part form (`7.3.0.55563`). Previously `VersionOrder.Parse` stripped all parenthesized text unconditionally, flattening `7.3.0 (55624)` to `7.3.0`, which caused it to compare equal to `7.3.0 (55563)` and older than `7.3.0.55563` (and match `IsSameReleasePrefix`), hiding real build updates as `Current`. `VersionOrder.Parse` now appends a leading parenthesized numeric build (`(55624)` or `(Build 140)`) to the numeric core while continuing to ignore descriptive parenthesized notes such as `(64-bit)`, `(07-06-2024)`, `(C233)`, and `(WinBuild.160101.0800)`. Special-casing Zoom with a custom recipe was rejected because the defect was in generic version ordering and affects any publisher using parenthesized numeric build numbers.

## 0.17.91 (2026-12-20)

**Add official publisher redirect resolution and scope filtering for Epic Games Launcher v2.** The redesigned per-user Epic Games Launcher (`0.x` version line, installed under `CurrentUser`) updates through Epic's official `HEAD` redirect endpoint (`launcher-public-service-prod06.ol.epicgames.com` redirecting to `content-download-egs.distro.on.epicgames.com/Builds/EGLv2/<version>+.../Windows/EpicGamesLauncherSetup.exe`), whereas WinGet's `EpicGames.EpicGamesLauncher` manifest still tracks the classic machine-wide WiX MSI (`1.3.x`), causing WinGet fallback to report a false inapplicable update. `OfficialSiteRecipe` now supports `VersionFromRedirect` (using `ScopedUpdateHttp.ResolveRedirectAsync` to read a single validated public HTTPS `HEAD` redirect `Location` without downloading the installer) and optional `Scope` filtering so `official:EpicGames.EpicGamesLauncher` handles per-user v2 installs with exact `Epic Games Inc.` Authenticode and installer `FileVersion` verification while leaving classic machine-wide v1 installs untouched. Blocking Epic Games Launcher in `application-policies.json` as a native-only app was rejected because Epic exposes a clean, verifiable official download endpoint.

## 0.17.90 (2026-12-14)

**Resolve WinGet portable packages from their official `<PackageId>_Microsoft.Winget.Source_8wekyb3d8bbwe` Uninstall registry key.** WinGet portable installations (such as `Gyan.FFmpeg` and `astral-sh.uv`) do not populate `productcodes2` in the WinGet SQLite catalog index, because WinGet synthesizes their Uninstall registry key as `<PackageId>_Microsoft.Winget.Source_8wekyb3d8bbwe`. Previously `WingetFallbackUpdateProvider` fell back to unique `name + publisher` matching, which failed on ambiguous package families like `Gyan.FFmpeg` (where `Gyan.FFmpeg`, `Gyan.FFmpeg.Essentials`, and `Gyan.FFmpeg.Shared` share `ffmpeg` + `gyan`) and on short 2-character display names like `uv` (filtered out by the 3-character minimum in `CatalogNameCandidates`). `WingetFallbackUpdateProvider.FindWingetIdentity` now checks verified `Uninstall registry` keys for a single unambiguous `<PackageId>_Microsoft.Winget.Source_8wekyb3d8bbwe` prefix and matches it directly against `packages.id` in the official WinGet index, while failing closed on unverified evidence, non-official source suffixes, malformed identifiers, or conflicting portable IDs. Relaxing the 3-character minimum on generic `name + publisher` matching was rejected to avoid false matches on short names.

## 0.17.89 (2026-12-10)

**Retry transient HTTP 429/502/503/504 responses in `ManufacturerDriverService.GetStringAsync`.** NVIDIA's driver endpoints intermittently drop a fast `503 (Service Unavailable)` on edge/origin misses, which previously failed both the NVIDIA graphics driver and NVIDIA HD Audio driver rows immediately without retry. `ManufacturerDriverService.GetStringAsync` now retries transient `429`, `502`, `503`, and `504` responses up to two times with short backoff (clamping positive `Retry-After` delta and HTTP-date headers to a 5-second ceiling and disposing each failed response before waiting) while failing immediately on permanent 4xx errors and request timeouts; multi-source fallback callers (`ReadIntelReleaseAsync` and `ReadManufacturerSourceAsync`) pass `allowTransientRetry: false` so a failing primary endpoint cannot exhaust their shared fallback deadline.

**Support Intel's newer AEM Download Center page template in `ManufacturerDriverService.IntelReleaseVersion`.** Intel migrated download record `727998` (Intel Network Adapter Driver for Microsoft Windows 11) to a newer AEM Download Center template whose `<meta property="og:url">` points to `dc-page-placeholder.html` and omits `<meta name="DownloadVersion">`, causing live I219-V driver checks to reject the valid page. `IntelReleaseVersion` now retains the legacy `<meta>` path (also rejecting duplicate `DownloadVersion` tags and conflicting `<link rel="canonical">` download IDs) and additionally parses the new template using balanced `<div>`/`<span>` extraction with anchored attribute matching, requiring both `<link rel="canonical">` and a single `cmp-teaser__info-section` block with a single matching `ID #<id>` and a single `Version` entry.

## 0.17.88 (2026-12-03)

**Let `Stop waiting (Store keeps running)` skip only the stalled Store app instead of aborting `Update All`, and include skipped items in the batch summary count.** Clicking `StopOperationButton` while waiting on a stalled Microsoft Store queue item previously set `_stopBatch = true`, aborting the rest of `Update All` and skipping all remaining apps. `StopOperationButton_Click` now cancels only the current Store queue wait when `_waitingForStoreQueue` is active so `Update All` continues to the remaining items, and `UpdateAllButton_Click` reports `failed + skipped` in `MassUpdateCompleteMessage`.

**Bound `SearchForUpdatesAsync` during Store queue apply and fall back cleanly to `Restart()` on timeout.** `NativeStoreUpdateClient.QueryAsync` previously had no timeout when `apply == true`, allowing a stalled Microsoft Store broker call to hang past the 3-minute stall guard. Apply queries now time out after 45 seconds, and `PrepareQueueAsync` falls back to `current.Restart()` when `StartQueuedUpdateAsync` times out.

## 0.17.87 (2026-12-02)

**Recognize Windows 11 per-app ShellExecute/PCA jobs launched directly by an unbound `explorer.exe`.** On Windows 11, `explorer.exe` itself runs outside any job (`InJob = false`), yet processes launched through `ShellExecute` (including Start Menu launches and `LaunchThroughDesktop` detachments) are placed in a per-app non-terminating PCA/ShellExecute job (`JOB_OBJECT_LIMIT_BREAKAWAY_OK`, without `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`) that does not contain `explorer.exe` in its process list. `UpdateHostLifetime.IsBenignDesktopShellJob` previously checked only whether `explorer.exe` was a member of the immediate job, causing detached launches to remain flagged as job-bound and blocking updates to running applications such as WhatsApp. `IsBenignDesktopShellJob` now also accepts a non-terminating immediate job when the direct parent process is verified by PID and creation time to be `explorer.exe` and `explorer.exe` itself is outside any job, proving no outer kill-on-close ancestor job can exist.

**Guard asynchronous `Progress<UpdateTransactionProgress>` callbacks against post-completion overwrites.** Late-dispatched `Progress<UpdateTransactionProgress>` callbacks on the UI thread could arrive after `ApplyAsync` failed (for example, `Quiescing` arriving after `FailedBeforeChange`), overwriting `UpdateRow.RunState` and leaving the inline progress bar and closing status stuck on screen. Both `MainPage.Updates.cs` (`ExecuteUpdateAsync`) and `MainPage.Drivers.cs` (`ExecuteDriverActionAsync`) now gate progress callbacks with `acceptingProgress`, and `ExecuteUpdateAsync` updates `StatusText` immediately on completion or pre-change refusal.

## 0.17.86 (2026-11-25)

**Wait for spawned child installer processes on silent EXE bootstrappers.** Self-extracting bootstrappers such as TechSmith `snagit.exe` unpack a child `Bootstrapper.exe` into `TEMP` or `ProgramData\Package Cache` and exit with code 0 before the child installer and `msiexec.exe` finish upgrading the product. Previously only interactive installers waited for spawned installer descendants, causing post-install verification to read the old version prematurely while the upgrade was still running. `UpdateExecutionService.RunStartedProcessAsync` now tracks and waits for spawned installer descendants (including `Bootstrapper.exe` and `Package Cache` processes, while ignoring launched user applications) on all `DownloadedExe` and `DownloadedZipExe` updates.

**Show the checked upstream release version on Current rows and normalize comma-separated file versions.** `UpdateCheckService` previously cleared `AvailableVersion` whenever `VersionOrder.Compare(available, installed) < 0`, which stripped valid 3-part upstream release versions (`6.43.18`, `8.0.5130`, `26.8.3`, `27.0.1`) on apps whose installed executable carries a 4th build component (`6.43.18.2`, `8.0.5130.4`, `26.8.3.1`, `27.0.1.13273`). `VersionOrder.IsSameReleasePrefix` now distinguishes same-release prefixes from genuinely older versions, `MacriumUpdateProvider`, `KyoceraUtilityUpdateProvider`, `NextcloudUpdateProvider`, `PythonInstallManagerUpdateProvider`, and `WslUpdateProvider` now retain their checked upstream version on `Current` results, and `VersionNormalizer` converts comma-separated PE versions (`6, 43, 18, 2`) to dot-separated form (`6.43.18.2`).

## 0.17.85 (2026-11-25)

**Rank explicit official-site recipes above generic installed Electron metadata.** Generic `ElectronBuilderUpdateProvider` (`app-update.yml`) previously ran at `InstalledUpdateProtocol` (400) while explicit reviewed `OfficialSiteUpdateProvider` recipes ran at `ProducerRelease` (300, specificity 95). When an application shipped an unsigned executable or omitted `publisherName` in `app-update.yml` (such as Antigravity), the generic provider failed with `UpdateStatus.Error` and blocked the reviewed official recipe that pinned SHA-512 and the trusted publisher. `ElectronBuilderUpdateProvider` now runs at `ProducerRelease` (300, specificity 80, `SkippableAfterHigherSiblingResolves = true`) so explicit official recipes always win cleanly and skip redundant generic probing once resolved (`Available`, `Current`, or `NewerReleaseKnown`).

**Redesign the WinUI 3 interface around unified top navigation, interactive KPI filtering, and full-tab inspectors.** Replaced scattered view buttons with a segmented top navigation bar (`Updates`, `Applications`, `Drivers`) with live badges and keyboard shortcuts (`Ctrl+1/2/3`, `Ctrl+F`, `F5`, `Esc`), opening directly on `Updates` at launch. Made summary KPI cards context-aware and clickable to filter each workspace cleanly, added draggable `GridSplitter` dividers between every list and inspector (including a new Driver Details inspector), fixed custom button `PointerOver`/`Pressed`/`Disabled` visual states via explicit `ControlTemplate` visual states, replaced plain-text source check output with structured cards and localized provider names, added inline per-row and persistent footer progress bars, and added single-application recheck, local install-folder opening, and right-click row context menus.

## 0.17.84 (2026-11-24)

**Offer hash- and signature-verified releases immediately without waiting for staged rollouts.** Holding back published releases behind `stagingPercentage` reproduced the 1 to 2 week delay of slow built-in updaters that Nax-Updater exists to avoid. Both `OfficialSiteUpdateProvider` and `ElectronBuilderUpdateProvider` now offer verified releases immediately once published, and `CHECKLIST.md` item 8 was updated accordingly.

**Support architecture-suffixed Electron channels, verified CDN downloads, and explicit Antigravity and Nax-* recipes.** `ElectronBuilderUpdateProvider` now falls back from `latest.yml` to `latest-{arch}-win.yml` and `latest-{arch}.yml` on HTTP 404/410 and permits public HTTPS CDN downloads when both an exact SHA-512 hash and a verified Authenticode publisher are present. Added official and GitHub recipes for `Google.Antigravity`, `Naxterra.NaxFolders`, and `Naxterra.NaxTranslate`.

**Stop stale fallback catalogs from masking failed official feeds as Current.** `WingetFallbackUpdateProvider` now marks catalog versions older than the installed version with `CatalogBehindInstalled`, and `UpdateCheckService` refuses to let such a stale fallback hide an earlier higher-authority `Error` or `Unsupported` result.

**Cache deterministic non-Store MSIX misses and refactor `MainPage` for responsiveness.** `StorePackageDeploymentService` and `MsixStoreUpdateProvider` cache deterministic unresolved non-Store MSIX families for six hours (never caching transient errors), cutting repeated 4 to 8 second lookups on every scan. `MainPage.xaml.cs` was split into focused partial files (`MainPage.Inventory.cs`, `MainPage.Updates.cs`, `MainPage.Drivers.cs`), progressive update list refreshes are throttled to 250 ms intervals, and initial selection defaults to the top actionable update row until the user selects another row.

## 0.17.83 (2026-11-21)

**Upgrade `Microsoft.WindowsPackageManager.ComInterop` to 1.29.380 and retry WinGet target preparation on COM server exits.** Starting with WinGet 1.29.380 and App Installer 1.30.x, elevated WinGet COM server manual activation switched from named pipes to local RPC (`ncalrpc`). The older 1.29.290 interop package timed out against App Installer 1.30.310 with `0x800706BA` (`RPC_S_SERVER_UNAVAILABLE`) when applying elevated machine-scope WinGet upgrades. Updating `Microsoft.WindowsPackageManager.ComInterop` to 1.29.380 aligns the elevated COM client transport with current App Installer releases, and wrapping `WingetPackageService` target preparation and pre-apply validation in `RetryWhileServerRestartsAsync` recovers cleanly when the WinGet COM server restarts between catalog checks and apply.

## 0.17.82 (2026-11-19)

**Broker elevated updates through an ACL-verified copy of Nax-Updater and protected staging.** Running elevated installers, Chocolatey, or WinGet through `cmd.exe` or user-writable temporary folders exposed elevated execution to standard-user file and environment tampering. Elevated updates now run through `PrivilegedUpdateHost`, which verifies that `Nax-Updater.exe` and its installation folder are protected against standard-user writes, binds the approved request hash across a private named pipe, stages installer files into an administrator-owned workspace under Program Files with hash verification, sanitizes `TEMP`, `TMP`, and `PATH`, and reclaims reboot-retained workspaces after the next Windows restart. If Nax-Updater is already elevated, it stages and runs directly in-process instead of spawning a second elevated worker. A portable copy outside a protected folder can still scan and apply per-user or Microsoft Store updates, but elevated updates require an all-users installation in a protected folder.

**Bind download and recipe metadata transports to public HTTPS endpoints.** `ScopedUpdateHttp` enforces public DNS HTTPS addresses, rejects private or loopback targets at socket connection time, disables automatic redirects, and validates each redirect hop against the configured allowed hosts.

**Use the Gemini Desktop payload to identify its architecture.** The registered Gemini launcher is x86. The same-name executable in the installed version directory identifies whether the desktop app is x64 or ARM64. WinGet still selects and verifies the installer for the matching installation. The update plan includes the exact paths of the launcher and the app.

**Retry a blocked Macrium release lookup through Windows curl.** Macrium's public release site challenged the .NET HTTP request. On a 403 response, the provider tries the same HTTPS resource with the Windows-supplied curl when no system proxy is configured for the host. It treats the vendor's legacy HTTP redirect as HTTPS and verifies the release host and major version. A failed retry leaves the release unknown.

## 0.17.81 (2026-11-18)

**Select the AusweisApp MSI for the installed architecture.** The 2.6.3 release introduced separate AMD64 and ARM64 installers. The x64 recipe also accepts the earlier unsuffixed MSI name. Both paths require the release SHA-256 and the Governikus Authenticode signature.

**Skip duplicate .NET Desktop Runtime patch offers.** Desktop Runtime 9.0.3 and 9.0.23 were installed side by side on x86. WinGet still listed 9.0.23 for the old entry and rejected it at execution. An equal or newer patch in the same runtime line, architecture and machine scope now settles the older entry when both its Windows registration and desktop runtime files are present. The app explains the two installed versions and keeps the older entry available for inventory.

## 0.17.80 (2026-11-17)

**Retry a stalled publisher version page once.** The PDF-XChange PRO version page timed out during a scan and answered normally when checked again. Each read attempt now has a 12-second budget that covers headers and body. A second timeout remains a check failure. Canceling the scan cancels the current request and skips the retry.

**Label GitHub releases that require manual installation.** A newer Nax-Updater release has an asset digest, but its recipe has no approved publisher signature policy. The row now directs the user to the official release page for manual installation. A recipe with an approved policy and missing asset details still reports pending verification.

## 0.17.79 (2026-11-16)

**Kyocera's TWAIN driver can be installed from its row, through Kyocera's own installer.** Kyocera listed TWAIN 3.4.1108 for the owner's ECOSYS MA2100cwfx, but it publishes no installer hash, so the row only pointed to the support page. The package was checked first: it is signed by KYOCERA Document Solutions Inc. with the same certificate identity as the installed 3.4.0328 files, it comes from Kyocera's own server, its signature covers the whole file, and its size matches Kyocera's listing to the byte. Its own version resource names only the self-extractor (KmSFX 2.3.1314), so the version cannot come from the file. The owner approved Kyocera's listing as the proof when it agrees with itself: the file name, Kyocera's version field and the address carry the same version, and the downloaded file has the exact listed size. Kyocera documents no silent switch; the package is its whole Product Library installer with a license page and a device search, and silent installs exist only as packages built in that wizard. Guessing switches by test installs was rejected, because a wrong guess could install printer drivers or Status Monitor and accept Kyocera's license for the owner. Kyocera's installer therefore opens and the owner finishes it. Nax-Updater waits for the installer processes it hands over to and then checks the installed version, which decides the result. Such an update is never part of "Alle aktualisieren", which runs without the user. The rule applies to every Kyocera utility whose listing agrees with itself, not to TWAIN alone, because a per-app exception was ruled out; today only the TWAIN listing agrees and is newer than the installed version.

## 0.17.78 (2026-11-13)

**Preserve result rows while scan progress arrives.** Every completed source check recreated all update rows, cleared the visible collection and added the rows again. This discarded list containers and selection repeatedly during a scan. Existing rows are now reused when their source and application are unchanged. A reference-based collection reconciliation inserts, removes and moves only affected rows, including sort/filter changes. Run outcomes still reset when the previous implementation would reset them. Regression coverage verifies stable row references, no reset notifications for streamed results, individual insertions and moves, filtering, and 150 successive arrivals.

**Refresh a contradictory WinGet availability result only for the exact installed registration.** WinGet's product-code search can report IsUpdateAvailable=false while its package-ID search reports true for the same installed version and product-code set. This prevented the x86 Visual C++ runtime update even though the command line listed it. Product-code lookup remains the identity anchor. Only one matching ID result with a positive availability signal, identical tracked version and identical complete product-code set can replace the negative result. Different, merged or missing x86/x64 registrations and unknown versions remain rejected. Source, target version, scope and applicable installer checks still run during assessment and preparation; no installer is applied during checks.

## 0.17.77 (2026-11-12)

**Read all supported Snagit Windows release lines from the publisher's history section.** The recipe read only the 2026 article. An installed 2027 version therefore had no same-major candidate and was reported as a failed check. The official Windows history section's JSON feed includes both annual release lines. The recipe still selects only the installed major, preserves the version-specific download URL and exact publisher-signature policy, and does not propose a paid major upgrade or a downgrade. Regression coverage includes current 2026 and 2027 installations, a patch within 2027 and a newer major that must be ignored.

**A temporary Store timeout remains a failed check until a fresh answer arrives.** Both a full rescan and the failed-check retry must start a new shared Store query. Regression coverage now exercises timeout-to-success recovery for multiple families without per-app native fan-out. A failed query is not evidence that apps are current, and the Store query never applies updates during a scan.

## 0.17.76 (2026-11-11)

**A Store query that lists updates no longer runs out of time.** On the owner's PC all 15 Store apps without a recent answer were reported as not checked, because the Store's one query for all apps did not answer within 25 seconds. The cause was not a slow Store: when "store.exe updates" lists updates (ChatGPT and WhatsApp that day), it ends with the question "Would you like to install the 2 Store update(s) now? [y/n] (y)". Nax-Updater has no console, and a console program it started without redirecting the input read its own hidden console and waited for an answer until the time limit. A probe started like the app waited 45 seconds until it was ended; the same query with a closed input answered in 8.8 seconds with "Failed to read input in non-interactive mode" and installed nothing. The Store query now starts with a closed input. Closing the input of every command-line query was tried first and rejected: a tool that reads the end of its input can take the default answer of its question, and that was checked only for the Store CLI. Zero Install, the Python install manager, the GitHub CLI and the native updaters therefore keep their inherited input; none of them has been seen asking a question. Answering "n" was rejected, because a changed question could turn a written answer into an install, and the question offers "y" as its default. Trying "--apply false" was rejected for the same reason: "--apply" is the switch that installs. Since the Store lists updates, every Store app is then checked individually, which took about 28 seconds for the Store apps on the owner's PC against about 9 seconds when the Store lists none. Reading the listed apps from the Store's table and treating every other app as current would bring back the short time, but it relies on the table's names and versions matching the installed apps and is left as a separate decision.

**Two corrections to the removal wait.** An installer word in a file name counts only at the end of the name or before a digit or a separator ("OneDriveSetup.exe", "setup64.exe", "AppUninstaller.exe"), so a resident helper such as "SetupHelper.exe" is no longer taken for the uninstaller and waited for without a limit. A registered uninstaller written as a short 8.3 path ("C:\PROGRA~1\App\App.exe") is turned into its long form before the uninstaller starts, while the file still exists, and compared with the running program in that form, so another instance of the application is no longer taken for a copy of the uninstaller. A launcher that is started with ordinary switches instead of a link still holds the removal until it is closed, as decided for 0.17.75.

## 0.17.75 (2026-11-10)

**Only a launcher link ends the wait for a first process early.** In 0.17.74 every first process except Windows Installer was waited for only two more minutes once the uninstall entry was gone. A WiX bundle or an InstallShield setup also removes its entry first and then shows its restart prompt, so a prompt left open lost the exit code that asks for a restart, and the change lock was released under a running uninstaller. The short wait now applies only to a registered command that hands a link to a launcher ("steam.exe steam://uninstall/730"), which is the case it was made for. Every other command is waited for until its first process ends. Telling a launcher that is started with ordinary switches from an uninstaller was rejected as not decidable; such a removal lasts until the launcher is closed. An entry that comes back within the two minutes (a removal that was rolled back) starts the count again.

**An uninstaller that restarts itself outside the temp folder is waited for.** 0.17.74 counted only temp-folder copies and Windows Installer as the uninstaller, so an uninstaller that restarted itself elevated or from another folder was dropped after ten minutes although the user still had it open. A left-behind process now also counts when it is an installer by its file name ("uninstall.exe", "unins000.exe", "setup.exe") or a copy of the registered uninstaller in another folder. Another instance of the registered program itself still does not count, because an application that is its own uninstaller ("Update.exe --uninstall") can start itself again and stay open.

## 0.17.74 (2026-11-10)

**A removal no longer waits without end for a helper, a browser or a launcher.** Since 0.17.72 a removal waits for the processes its uninstaller started, because NSIS uninstallers hand over to a copy of themselves. That wait had no limit: when the user canceled the uninstaller and a helper or a browser it had started kept running, every action stayed locked and the window could not be closed. A left-behind process now counts as the uninstaller itself when it runs from a temp folder (where NSIS and Inno Setup copy themselves) or is Windows Installer; it is waited for as long as it runs, because the user has it open. Any other left-behind process is waited for at most ten minutes after the last uninstaller process ended. Counting a process with the registered uninstaller's file name as the uninstaller was rejected, because an application that is its own uninstaller ("Update.exe --uninstall") can start itself again and stay open. A registered command can also start a program that stays open after the removal, such as a game launcher, and the removal then lasted until the user closed it. Once the uninstall entry is gone, the first process is now waited for two more minutes only. Windows Installer is excepted and always waited for: it removes its entry before it asks for a restart, so ending the wait would lose the exit code that says a restart is needed and would let the next change start under it.

**More spellings of a prerelease are recognized.** Only the first word after the numbers was read. "3.0 Release Candidate 1", "3.0 Technical Preview", "3.0 Public Beta 2", "3.0-CTP1" and "1.2.3-x64-beta1" therefore counted as the finished release, which was then never offered. The unmistakable words now count wherever they stand, and one prerelease in two spellings ("RC1", "Release Candidate 1") is the same version. Words that also occur in product names ("edge", "next", "test") still count only in first place. A single letter followed by three or more digits ("1.2.3 b456") is a build number and no longer a beta, which had offered a release as an update of itself. A bare letter ("2.0b") stays a patch level: reading it as a beta was rejected, because patch releases such as "1.0.2a" and "7.1a" are written the same way and a beta nearly always carries a number.

**A database driver or a driver tool is an ordinary program.** The rule that keeps driver packages out of package catalogs went by the word "driver" alone. It also caught "Microsoft ODBC Driver 18 for SQL Server", JDBC drivers, "Display Driver Uninstaller" and "Driver Booster", and its message sent them to the Drivers view, which lists devices only. Names with a database interface (ODBC, JDBC, OLE DB), with a database word directly before "driver" ("Oracle Database Driver") or with one of these whole tool names are no longer taken for device drivers, and the message no longer promises a row in the Drivers view. Excepting single words such as "Genius", "Easy" or "Kit" was rejected, because they also stand in the names of real device drivers ("Genius WebCam Driver"), and a device driver must never become part of "Alle aktualisieren". A name that stays unclear therefore still counts as a driver.

**Smaller corrections from a review of the whole project.** The cache sweep also waits for an inventory that read all of its sources, does not read or delete through a junction in the cache, and names a version folder the way Windows stores it, so the download of an offer such as "1.2." is no longer removed with every scan. An update that Windows finished on its own counts as completed only when the app reached the offered version. When the rescan after an update is stopped, the offers from before the update no longer stay installable. The Store query is started off the window's thread. A shared driver check that ended by a time limit of its own is replaced by a fresh one instead of being shown as a failure. The patterns for package IDs and versions in elevated commands refuse a value that ends in a line feed. An error on another thread than the window's still ends the app, but it is now written to last-error.txt first; the 0.17.72 entry below said more than the handler did and is corrected. The entries for 0.17.72 and 0.17.73 carried the date of the following day.

## 0.17.73 (2026-11-09)

**A slow Store answer no longer multiplies the scan time.** A scan on the owner's PC took 83 seconds. The Store's one query for all apps answered "no updates" after 15 to 18 seconds that evening, against about 5 seconds earlier the same day. Its limit was 12 seconds, so the scan fell back to one native query per app, and the Store answers those one at a time: 14 apps took 15 to 27 seconds each. The query may now take 25 seconds, which still fits into the 30 seconds one source check may take, and it starts together with the inventory. The same scan then took about 21 seconds, of which the Store's own answer was 18. When the query runs out of time, no per-app queries are started. An app with a "no update" answer from the last six hours stays current, and any other app is reported as not checked. Falling back to per-app queries after a timeout was rejected, because they go through the same slow service and would bring the long scan back. For the same reason the recheck that a scan gives failed Store apps after an 11 second cooldown is skipped for this outcome. A late answer of the Store that lists updates or cannot be read still leads to the per-app checks, so an earlier "no update" never covers a listed update.

## 0.17.72 (2026-11-09)

An independent review of the whole project produced the following changes.

**A signer is the whole name on the certificate.** The expected signer only had to occur somewhere in the certificate subject, so "Redmond", "C=US" or a single letter passed for a Microsoft certificate. For publishers without a published hash the signature is the only proof. The expected name must now equal the subject name or the organization. Twenty of the 28 names in use were compared with real certificates on the owner's PC and all match as they are.

**Only a prerelease word makes a version older.** Any text after the numbers was read as a prerelease, so an installed "7.1a" or "2.6.12-I001" counted as older than "7.1" or "2.6.12" and the same release could be offered as an update that never completed. Known prerelease words keep their meaning, a patch letter or a patch word with a number is newer, and other text is ignored. Treating all unknown text as newer was rejected, because an unknown prerelease word would then be offered to an installation that follows final releases.

**A removal waits for the processes its uninstaller starts.** NSIS uninstallers copy themselves, start the copy and exit at once with code 0, so the removal was reported as finished and the next change could start while the real uninstaller was still open. The wait also ends when the uninstall entry is gone, so a page that an uninstaller opens in a browser at its end does not hold it.

**Chocolatey package IDs and versions are checked before the elevated command.** They come from a feed and were placed in a cmd.exe command line as they were. Only the characters of NuGet IDs and versions are accepted now, as for WinGet.

**A package named as a driver is not installed from a package catalog.** Driver packages were kept out of WinGet and Chocolatey by a list of product names. Any other driver package that a catalog matched could have become an installable row and with it part of Update All. The name rule ("Driver", "Drivers", "...treiber") was chosen over correlating packages with devices, because it needs no device data in the application check and errs on the side of not installing.

**Kept download parts belong to one server file, and the cache is swept.** Parts of an interrupted large download were reused by their length alone, and installers were deleted only when their update was verified at once. Installers of updates that were confirmed after a restart, of failed attempts and of superseded versions stayed (496 MB on the owner's PC). After a check in which every source answered, the cache now keeps only what a current offer needs. Driver packages stay, as the owner decided.

**One WinGet index copy per run.** Every check service copied the 9 MB index to the temp folder, and one update creates several services, so Update All left dozens of copies. One copy is shared, replaced when WinGet installs a new index and removed when the app ends.

**Small server answers are read through a size limit, and an unexpected error on the window's thread no longer ends the app.** A server that names no length could make the app buffer an endless answer. An exception that no handler caught ended the process, possibly while it waited for a running installer; it is now shown and written to last-error.txt, and a language file that cannot be written no longer throws at the end of an update. The Git for Windows tag rule now also applies when the GitHub API is unavailable.

**Not changed.** Running applications are still closed and, if necessary, ended after a short wait, as the app states next to every update; the owner does not want a confirmation step. Installers still start from the per-user cache, because a folder that only administrators can write would need a service; the installer file itself is verified and locked until it has run. The MSI keeps its per-user registry values as key paths of the shortcut components, because Windows Installer's validation requires them for components in the Start menu and desktop folders: a test build with machine-wide key paths failed with ICE38, ICE43 and ICE57.

## 0.17.71 (2026-11-09)

**Install the reviewed MSI audio package from the Drivers view.** The exact motherboard's live catalog publishes Realtek 6.0.10007.1 with an archive SHA-256. The inspected package contains the exact codec/subsystem in HDXMSI.inf, a trusted Realtek-signed setup.exe, supporting CABs and configuration, and a supplied silent response file with automatic restart disabled. Only this version, URL and hash enable the installation recipe. Unknown replacements keep their source link. Download redirects are restricted to MSI's two verified download hosts. Companion extraction is opt-in, requires a release hash, rejects unsafe or duplicate paths, preserves subdirectories, locks all payload files and participates in the execution fingerprint. Existing single-file ZIP recipes keep their behavior.

**Require evidence of the OEM driver after a provider transition.** Microsoft's inbox audio driver has a 10.x version, while Realtek uses 6.x. Numeric ordering previously could falsely report success before Realtek was installed. Revalidation now checks the actual installed driver before claiming the target. MSI audio verification and recovery require the same present MEDIA device, exact hardware/subsystem, Realtek provider and exact target version. An unchanged inbox driver, unreadable source or absent OEM evidence cannot complete the operation. Driver restart requests retain the existing pending-reboot behavior. Regressions exercise archive preparation, companion integrity, failed hash/publisher checks, ZIP path attacks, provider transitions, recovery and transaction outcomes without running a driver installer.

**Keep Intel checks usable when a regional source is unavailable.** After both ordinary HTTP sources fail, the bounded browser transport can read only the four supported primary Intel download pages. It still requires exact download-record metadata, retains the shared deadline, and never weakens certificate validation or changes DNS policy. Regressions simulate a blocked regional TLS connection, verify the main-site allowlist and reject a browser response for a different download record.

## 0.17.70 (2026-11-09)

**Read live manufacturer catalogs and the exact bundled payloads.** Intel's English pages reject ordinary HTTP clients, while its official regional pages expose the same download IDs and release metadata. The fallback validates both record identity and version within one source deadline. Chipset, Management Engine, RST and Ethernet now query these pages. Ethernet's live package was 31.3 rather than the old fixed 31.2.2 reference; its exact Windows 11 I219 INF still carried 12.19.2.64. The archive is verified against Intel's published SHA-256 or SHA-512, retained by hash, and checked again before reuse. A version is read only from the exact applicable INF. Installation plans retain whole-archive SHA-256, exact hardware and WHCP catalog validation. Unmapped RST releases remain informational rather than inferring boot-storage applicability.

**Use the existing browser runtime only when a public catalog requires it.** MSI, Dell and Razer require a browser transport for reliable catalog content. A hidden isolated WebView query uses an exact source allowlist, disables browser caching, denies permissions, popups and downloads, and never uses a user's browser profile. The query bypasses the normal app window and single-instance startup, returns a bounded UTF-8 response, and closes. Source checks share a query within the scan and cancel its process tree on cancellation or deadline. The result is still validated by the core parser; HTTP success, a challenge page or unrelated product cannot establish currency. There is no browser fallback for arbitrary update-provider URLs.

**Compare each driver's own version scheme.** MSI audio is bound to both the exact motherboard and Realtek subsystem. Its OEM package is available without automatically replacing the Microsoft inbox driver. The exact board catalog also checks whether MSI publishes a separate software-interface package. Dell's current catalog separates its verified monitor INF from monitor firmware and HID versions. Razer reads current firmware versions rather than checking for old mapped version strings. NVIDIA HD Audio is compared with the audio module in the current graphics package's official release notes, decoded with PdfPig. VMware drivers follow the live Windows Workstation feed without comparing application and INF versions. Xvdd is bound to its installed Gaming Services INF and exact public Store family/architecture; Store publication is not installation eligibility. The synthetic controller is bound to Xbox Service's local payload without claiming an independent latest-release feed. WD's live guidance confirms inbox servicing and its legacy SES restriction. Drivers remain outside Update All.

## 0.17.69 (2026-11-09)

**Driver coverage counts fresh source checks, not one result status.** The old counter included only source-only rows with a version, excluding successful current and available results. Each result now records whether its evidence is a live catalog, a retained release or support guidance. Only successful live checks count as checked. Row failures and failed fallback checks join inventory problems in the problem count and filter. A retained release cannot establish that a driver is current; the Dell monitor reference also no longer echoes the installed version. Intel chipset HTTP failures and incomplete Razer pages remain visible as failed checks instead of silently claiming success. Fixed Intel Ethernet and RST packages remain reference releases, preserving exact applicability and existing verified installation plans without claiming a latest-catalog lookup. Deterministic regressions cover mixed evidence, errors, HTTP 403, HTTP-200 challenge content, real catalog matches and reference comparisons.

## 0.17.68 (2026-11-08)

**The Store CLI protocol is decoded as UTF-8 in a windowed host.** The first installed startup test fell back to individual searches and took 24.51 seconds, despite passing console profiling. A console-less probe reproduced UTF-8's ellipsis being decoded as ANSI text; the strict response parser correctly rejected it. Store batch queries now request explicit strict UTF-8 decoding without changing the encoding defaults of other query tools. A WinExe regression fixture emits the real protocol bytes, invokes the production query runner with no attached console, and is required by packaging. It rejects the original decoding behaviour and passes with the fix. The real Store query from the same console-less context returned NoUpdates in 6.58 seconds. The batch deadline is 12 seconds to allow windowed process startup.

## 0.17.67 (2026-11-08)

**One fresh Store check replaces repeated native searches when no updates are available.** A full check could spend tens of seconds asking the Store broker separately for package families and SKUs. Store checks now share one read-only `store.exe updates` query from the registered Store package. Only the complete, successful no-update response can settle a resolved family; queue state is read again afterwards. Offers, errors, timeouts and unrecognised output fall back to exact per-family and per-SKU checks without reusing a cached negative. Transaction revalidation keeps its exact individual checks. Each scan gets a separate batch lifetime even when its checker is reused. Regressions cover shared queries, cancellation, fallback offers, errors, operations queued during the batch, and an update appearing between scans. The measured Store-only scan with an empty application cache improved from 17.24 seconds and 26 native requests to 7.50 seconds (4.23 seconds on a later run) and zero per-SKU requests, with identical results for all 42 families. Full checks completed in 6.85 seconds plus 2.41 seconds for inventory.

## 0.17.66 (2026-11-06)

**Packaging verifies the actual MSI version.** During local verification the 0.17.65 candidate contained an incrementally reused 0.17.64 MSI, so its successful setup left the old app installed. That candidate was not published. Packaging now rebuilds the MSI target and reads ProductVersion directly from both language databases before bundling. A stale-version rejection was reproduced against the actual old MSI; positive and negative metadata checks are part of packaging. Both installer project defaults follow the application version.

**WinGet must preserve an installed MSI's scope.** SoundCraft 0.17.0 failed its launch condition because WinGet's machine-scope selection did not pass ALLUSERS=1 to the dual-purpose MSI. Both the elevated CLI and COM execution paths now append that property for machine-scope MSI/WiX installers, retaining the publisher's default switches and leaving per-user, unknown-scope and EXE/Burn installers alone.

**Store revalidation reads its exact live package instead of the whole machine.** Every preparation and verification used to repeat registry, shortcut and complete MSIX discovery and refresh the unrelated WinGet catalog. Store transactions now reread only their registered package family, with current policies, manifest, version, architecture and process bindings. Catalog refresh runs only for sources permitted for the selected management modes. A normal full scan and conventional-app revalidation retain their complete inventory. Measured full inventory took 2.13 seconds; exact App Installer, ChatGPT and Camera reads took 20.5, 19.7 and 28.0 milliseconds with matching version, path and policy. Uncached Store eligibility searches still took 16.6-18.7 seconds for 42 packages; this measurement is separate from the warm 6.37-second saved full check.

**Retry preserves only independent, valid assessments.** A retry could keep an expired update offer, leaving an update button whose plan execution would reject. It could also keep a Firefox-maintenance or superseded-registration status after its supporting application check changed. Retry now checks these rows again, retaining valid independent results without extending their plan lifetime. Companion and registration reconciliation runs only after retained and retried results are merged: reconciling the retry subset could mark maintenance current while ignoring a newer retained Firefox installation. Deterministic regressions cover expired and fresh plans, failed dependency checks, and mixed retained/retried Firefox installations.

## 0.17.64 (2026-11-04)

**Nax-Updater stays a simple updater.** The Update All review, the update history, skipping or holding a release, copying diagnostics and the driver details were removed again. The owner's rule is that Update All updates everything with one click, and every extra dialog or button worked against that. The fixes made alongside them stay: durable state files, the removal of interrupted writes, the scan that checks drivers once and Kyocera conditionally, and the MSI scope.

## 0.17.63 (2026-11-04)

**The Update All review describes queued Store items.** ChatGPT and XBOX appeared as "version → —", because Windows had already queued their Store updates and the target version is unknown; the batch only resumes Windows' operation. Such entries now say that the update Windows queued is resumed, and a Store package without a known version says that the Store decides it.

## 0.17.62 (2026-11-03)

**Driver details cannot end the app.** Reading a group's devices takes a while, and a second click or a driver install's confirmation could open a second dialog, which Windows refuses with an exception that ended the process. The details now open only when no update runs and no other details are loading, a driver install waits for them, and any failure is shown in the status bar. The loading message no longer replaces a status written meanwhile.

**URL redaction keys on the host after the "@".** The rule for a password with an unencoded "/" kept a dotted user name such as john.doe and cut the host from "/@scope" paths on hosts without a dot. Text up to such an "@" is now removed only when a host name with a dot follows it, and either the URI parser failed or no host name with a dot precedes the first "/".

## 0.17.61 (2026-11-03)

**Driver details show evidence and the way back, not a rollback.** After a driver update the owner could not see what the device ran before, whether the old package was still on the PC, or whether the new one waited for a restart. The driver view now shows this per device, read from pnputil's XML list of matching drivers, which is language-independent and needs no administrator rights. The registry's driver database was rejected, because on this Windows build the readable copy under SYSTEM was outdated and the DRIVERS hive is not readable without elevation. An automatic rollback was rejected, because a wrong storage driver can keep Windows from starting; the details describe the way back in Device Manager instead and warn for storage drivers. The details are read when they are opened, so a scan stays as fast as before.

## 0.17.60 (2026-11-03)

**A fresh driver check replaces the scan's result.** After "Herstellertreiber prüfen" showed a newer state, switching views within five minutes of the scan brought the scan's older driver result back, so a driver installed from a manufacturer page could look available again. A fresh check now ends the reuse of the scan's result.

**The Kyocera cache is read and written under one lock.** The scan's background driver check and a later check of the driver view can use the cache at the same time, and one writer's entry could pair with the other's body. A UTF-8 byte order mark at the start of a Kyocera file is also removed before parsing.

**An unreadable driver key is reported.** Without Win32_PnPSignedDriver, a present device whose named driver key cannot be read would have been taken for a Microsoft device and left the driver view silently. It is now listed as a check problem. A device with no driver at all stays silent, because that is a normal state.

**The user part of a URL is taken from the URL parser.** The previous rule cut at the last "@", which kept a token followed by an "@" in the path and could cut away the host. The user part now comes from .NET's URI parser, and the rule for a password with an unencoded "/" only applies when no host name with a dot stands before the "@".

**The advice for unreadable choices fits the error.** Holding or skipping again replaces only a damaged file, so the advice is no longer given for a locked file.

## 0.17.59 (2026-11-03)

**A scan checks the drivers once.** Measured on the owner's PC, the update check took 7.0 to 8.5 s, and its slowest parts were the four driver rows of the update list (5.6 s, a full manufacturer driver check) and the Kyocera utilities (5 s); opening the driver view then ran the same driver check again (4.3 to 6.2 s). The driver check now starts together with the application inventory, the update list and the driver view share its result, and both ask Kyocera through one catalog. A scan followed by the driver view went from 13 to 17 s to 6.4 to 6.8 s, the update check alone to 4.5 to 5.1 s, with identical driver rows. Caching driver results across scans was rejected, because a driver can change outside Nax-Updater; the reuse is limited to five minutes and ends with any change Nax-Updater makes.

**Kyocera's files are fetched conditionally.** Kyocera's index is 480 KB and changes rarely, and the server sends an ETag and Last-Modified. Each file is kept with them and requested with If-None-Match, so an unchanged file comes back as 304. The cached data only names versions and pages, because Kyocera publishes no hashes and nothing from it is installed automatically.

**Win32_PnPSignedDriver is no longer read.** It took 1.7 s per read against 0.35 s for the device list, and since 0.17.52 the device's driver key already supplied version, INF, provider and date. Name, class and manufacturer come from the device list.

## 0.17.58 (2026-11-03)

**A damaged choices file can be replaced from the app.** The hold and skip buttons read the current choice before changing it, so a damaged file made every click fail and kept Update All stopped until the file was deleted by hand. The buttons now toggle inside the write, which keeps a damaged file aside and starts a new one, and the message that stops Update All names this way out.

**Leftovers of interrupted writes are removed.** Each write uses a temporary file of its own, so an interrupted one left a file that nothing removed. Before each write, the leftovers of the same file are deleted, together with the fixed temporary name of earlier versions. Only one writer exists for each file and only one Nax-Updater runs per session, so such a file can only be a leftover.

**URL redaction covers tokens with dots and passwords with a slash.** A JSON web token in a path segment and a password with an unencoded "/" were left in copied diagnostics. Path segments with dots now count as tokens unless they end in a short file extension, and the user part of a URL ends at its last "@", while an "@" in a path and a port number are kept.

## 0.17.57 (2026-11-03)

**Unreadable skip and hold choices stop Update All.** A damaged or locked choices file was read as empty, so every held application and skipped release went back into the batch without a warning. Reading now reports the failure, Update All does not start and names the reason, and only a new choice by the owner keeps the damaged file aside and starts a new one.

**Small state files are written durably.** The journal, the history, the choices and the Store search cache were written to a shared temporary file without forcing it to disk before replacing the old file, so a power loss could leave a truncated file. They now use a temporary file of their own that is flushed to disk first, and a damaged file is kept aside under a time-stamped name, so a second damage cannot replace the first copy.

**Copying diagnostics cannot end the app.** Another program holding the clipboard made the copy throw, which ended the process, possibly during an update. The failure is now shown instead. URLs in the report also lose a user name and password before the host and long random path segments, where signed links can carry their token.

**A skip stays visible while the application is held.** The skip button followed the combined state, so a skip set before a hold could not be cleared while the hold lasted. It now follows the skip itself.

## 0.17.56 (2026-11-03)

**A release can be skipped and an application held.** A bad release or a compatibility constraint previously meant deselecting the entry in every Update All review. A skip now covers exactly one release, and a hold keeps the application out until it is released. Both stay checked and can be updated one by one, because the owner still wants to see what is available. The choice is keyed to the correlation key, which survives a change of provider and an MSI major upgrade; keying it to the provider or the product code was rejected, because the choice would silently disappear.

**Diagnostics are redacted before they are copied.** A failed row can be copied as a report for an issue. Paths, the user and computer name, URL query strings and credential-like values are removed by default, because signed download links and local paths would otherwise land in a public issue. The report stays English so that it reads the same for everyone who handles the issue.

## 0.17.55 (2026-11-03)

**Update All shows its batch before it runs.** Filtering the update list never changed which entries Update All includes, so the batch was not visible as a whole. The button now opens a review of every entry with its installed and target version, its source and the running programs it will close, and entries can be deselected. All entries start selected, because the owner's rule is that Update All updates everything without clicking apps one by one. Drivers stay outside the batch.

**Finished updates are kept in a history.** The recovery journal holds only the latest transaction, so after a batch the earlier outcomes were gone once the window closed. A separate history file now receives every finished outcome with its versions, source, exit code and reason, capped at the newest 500. Extending the journal was rejected, because recovery must read exactly one unfinished transaction, and a damaged history must never affect it.

## 0.17.54 (2026-11-03)

**An MSI update keeps the all-users scope.** The PdfCraft 0.18.0 update failed with 1603, and Windows Installer logged that the app was already installed for everyone and that ALLUSERS=1 had to be passed. Nax-Updater runs an MSI update elevated only for a copy installed for all users, but none of its MSI recipes passed ALLUSERS, so a package that can install either way ran in the per-user context. Every elevated MSI update now gets ALLUSERS=1 unless its recipe sets ALLUSERS itself. The same PdfCraft package installed with that argument and replaced the earlier copy. Adding the argument to each recipe was rejected, because the three providers that build their own MSI plans would still have lacked it.

## 0.17.53 (2026-11-03)

**The RST row describes the live storage controller.** The row took the highest driver version of all its members, including registrations of controllers that are no longer connected, and the hardware ID of whichever member came first. A retained registration on a newer driver could therefore make an outdated live controller look current, also when an update was verified. The version, hardware ID and INF now come from one live controller, and with several the oldest driver decides. Every driver row now takes its hardware ID from the device whose version it shows.

**A restart request survives an error while verifying.** When reading the installed state threw after an installer had asked for a restart, the outcome was decided without the restart, so a driver could be reported as updated instead of waiting for Windows to restart. Every path after the installer ran now applies the same rule as the normal path.

**Store recovery uses the live rule.** The live check accepts a Store package only at exactly its target, while recovery after a restart accepted any newer version. A newer version that Windows installed on its own is no longer recorded as the success of the interrupted update.

**Downloads end on their own.** A server that stopped sending the body kept the update and the window open until the user canceled, because the HTTP timeout ends with the response headers. A download now fails after 60 seconds without data. A server that advertises byte ranges but answers with the whole file is downloaded once in a single response instead of failing on every attempt.

**Partially updated device groups stay unverified.** The same review noted that when only some devices of a shared driver group reach the new version, the group splits and verification can no longer find the approved device set. The result is then reported as unverified, which is the correct outcome for a partial update, so this was not changed. Tracking each member's result was deferred, because no driver that Nax-Updater installs today belongs to such a group.

## 0.17.52 (2026-11-02)

**A connected device's driver version is read from its own driver key.** After the Intel I219 and TP-Link updates, Windows had installed the new drivers and the device's driver key held them, but Win32_PnPSignedDriver kept reporting the replaced drivers inside the running app for more than a minute. The update was therefore reported as unverified, and the driver key, read again as a registration, showed the same adapter a second time as not connected. The version, INF, provider and date of a connected device now come from the driver key that its device entry names, and that key is no longer listed as a separate registration. Waiting longer was rejected, because the stale answer outlasted any reasonable wait.

## 0.17.51 (2026-11-02)

**A driver install is verified for about 31 seconds instead of three.** TP-Link's setup for the Archer TBE400UH installs its files, starts a helper that adds the INF, and the adapter then restarts. Windows logged the new driver as installed a few seconds after the setup returned, while Nax-Updater had already read the old version three times within about three seconds and reported the update as unverified. A manufacturer driver is now read up to six times with growing pauses, and an application keeps the short check. A longer fixed wait for every update was rejected, because applications report their new version at once and a failed update should not hold the window for half a minute.

**System.Security.Cryptography.Pkcs and System.Management follow the .NET 11 runtime.** NuGet reported a high and a moderate advisory for Pkcs 10.0.11. Both packages now use the version that matches the bundled .NET 11 runtime, and THIRD-PARTY-NOTICES.txt carries the notices text of that version.

## 0.17.50 (2026-11-02)

**Nax Event Viewer is checked against its GitHub releases.** The app has published releases on GitHub, but the source list had no entry for it, so its row said that no verifiable update source exists. It now uses the same rules as Nax-Notepad: the installer asset is chosen by its name, its SHA-256 must match the digest GitHub publishes for the asset, and the installation keeps the scope it already has. Nax-DeepL stays without a source, because its repository has no release yet.

## 0.17.49 (2026-11-02)

**Per-user registrations are read once.** Windows keeps one `HKCU\Software` for 32-bit and 64-bit programs, and only `HKLM` is split into two views. The inventory read the user hive in both views, so every per-user uninstall entry appeared twice. Entries with an install path were merged afterwards, but rustup's entry has none and showed up as two update rows. The user hive is now read in one view.

## 0.17.48 (2026-10-31)

**The license changed to the Nax Source-Available License 1.0.** You may still install and use the app. Modifying, redistributing or selling it needs written permission.

## 0.17.47 (2026-10-30)

**Intel RST installs directly, with Intel's license accepted by the owner.** Intel's silent RST installation requires `-accepteula`, which accepts Intel's EULA. The owner accepted it for RST on 2026-10-30, so the RST row now offers Intel's `SetupRST.exe` 18.7.6.1010.3, bound to the SHA-256 that Intel publishes on its download page and to Intel's signature, and runs it as `-onlydriver -accepteula -silent`. The license decision covers only RST. The controller stays in the RST row after the update, when Windows names it "RST Premium Controller", and Windows needs a restart to load the new storage driver.

## 0.17.46 (2026-10-30)

**A nested EXE installer is extracted by its own extension.** The extraction step accepted only MSI files, so every TP-Link install from 0.17.45 would have failed after the download without running anything. The plan kind now decides the expected extension, the messages speak of the nested installer, and a TP-Link package is chosen by the date folder TP-Link files it under. With two different files on the newest date, or without that folder, nothing is offered.

## 0.17.45 (2026-10-30)

**A manufacturer's signed driver installer from its own server may be installed without a published hash.** TP-Link publishes no hash for its driver packages, so the TP-Link adapter was only forwarded to TP-Link's page. The owner decided that a package from the official manufacturer site, not a third-party site, may rely on the signature. TP-Link's ZIP holds one Inno Setup installer signed by "TP-Link Systems Inc.". The new kind `DownloadedZipExe` downloads it only from static.tp-link.com, requires that exact signature on the nested installer, and runs it silently. Beta packages are never offered. Intel RST stays forwarded, because its silent install requires accepting Intel's license (`-accepteula`), which is not a signature question.

## 0.17.44 (2026-10-30)

**Intel RST and chipset results claim only what is known.** The RST row is compared only for a readable driver version on a 400-series SATA controller (PCI device IDs 06D0 to 06DF), because a device without a readable version or another platform's controller would otherwise get a false result. Intel's chipset page refuses scripted requests, so the chipset row compares the installed utility with the last release Nax-Updater verified there and says so. Driver catalogs are the only non-program files whose signature is read as a signed message, and download pages over http open as well.

## 0.17.43 (2026-10-30)

**Direct driver updates read the signer of the driver catalog.** A driver package is verified through the signature of its catalog file (.cat), a signed PKCS #7 message that Windows accepts. The signer was read only from signed program files, so the Intel I219 update stopped with "The file does not contain an Authenticode signature". The signer is now read from the catalog's CMS signature.

**NVIDIA's driver service replaces its old search page.** The old search page still listed 617.42 as newest while NVIDIA's driver service listed 621.01, so an installed 621.01 was compared with an older driver. The service is asked for the exact product, and only final WHQL Game Ready drivers count.

**Intel chipset and RST rows compare versions.** The chipset row now compares the installed Chipset INF Utility with Intel's package. The RST row compares the storage controller's driver with the driver inside Intel's RST 18.7.6 package, whose readme lists the 10th generation SATA controller. Windows' inbox driver 15.44 is older, so Intel's package is offered as its download page, because replacing the boot storage driver is left to Intel's installer.

**SAP Cloud Connector is checked on SAP's development tools page.** SAP hands out the installer only after its license is accepted on that page. The new recipe option `licenseAcceptanceRequired` reports a newer release with SAP's page and never downloads it, because Nax-Updater does not accept terms on the owner's behalf.

**Download pages open reliably, and Kyocera checks are bounded.** "Exakten Download öffnen" did nothing when Windows' launcher declined, so the shell opens the page then, and a failure is shown. Kyocera's support site gets the same 10-second limit and 8 MB size limit as other manufacturer sites, a failed Kyocera download is tried again for the next row, every installed printer model counts, and a failed printer-driver query is reported instead of reading as "no printer".

## 0.17.42 (2026-10-30)

**Kyocera printers and their utilities are checked against Kyocera's own support site.** The Kyocera entries appeared as applications without a source, and the printer itself was missing from the driver view because a network printer has no present PnP device. Kyocera's regional download pages load their driver lists dynamically, but the global user support page that they link to publishes one JSON file per model with versions and download addresses. The KX driver now appears in the driver view, and the utilities are checked against the same model file. Kyocera publishes no hashes, so newer packages are reported with their exact download page and are not installed automatically.

**Downloads always send a User-Agent.** Intel's download mirror answered the Ethernet driver download with 403 Forbidden because the request carried no User-Agent. The downloader and the shared HTTP client now always identify Nax-Updater.

## 0.17.41 (2026-10-30)

**WinGet's catalog refresh is retried until its server stays up.** Installing a fresh catalog package makes WinGet's COM server exit, and its own log showed the next server exiting again 0.3 seconds later. Nax-Updater retried only once, so all 13 WinGet fallback checks of that scan failed with an RPC error (0x800706BE). The refresh and the package assessment now retry up to four times after a server exit, pausing one, two and three seconds between attempts; any other error is still reported at once.

## 0.17.40 (2026-10-29)

**Column headers are centered and the driver action column fits the German labels.** The plain-text column headers sat higher than the sortable ones in both lists, and the driver action buttons cut off German labels such as "Exakten Download öffnen". The headers are now vertically centered, the driver action column starts wider (the name column a little narrower), and each action button shows its full label as a tooltip. The status line no longer keeps saying that the manufacturer drivers are being checked after the check has finished or a removal has failed.

## 0.17.39 (2026-10-29)

**A driver that asks for a restart still locks further changes.** Windows reports a staged driver package's version at once but keeps the old driver loaded until the restart, so the 0.17.38 rule (a verified target with a restart request is completed) would have let further driver or application changes start on top of an unfinished driver swap. Driver installs with exit code 1641 or 3010 therefore stay pending until Windows restarts, also after the application is restarted. An application row that completed with a restart request now says so in its own result.

## 0.17.38 (2026-10-29)

**A verified update whose installer asks for a restart is completed, and Update All goes on.** LibreOffice's MSI installed 26.8.2 and returned 3010 because files were in use. The update was held as pending a restart, counted as failed, and Update All stopped, so the two remaining updates were skipped. When the installed version is verified at the target, the restart request now only adds a note, and a journal entry left waiting for a restart no longer blocks changes once its target is installed. An update whose target cannot be verified before the restart still waits for it and still stops further changes.

## 0.17.37 (2026-10-28)

**Translating a message never fails.** The translation runs inside the interface's error handlers, so an exception there would end the application. A text that cannot be translated within the time limit, or whose template does not format, is shown in English. Values inside a template are limited in length and never cross a sentence, clause or line boundary, and only a bounded number of translated texts is cached.

## 0.17.36 (2026-10-28)

**Messages from the checks are shown in German through a catalog of sentence templates.** About 570 English sentence templates in the core library produced the notes, source check results and error messages, and the German interface showed most of them in English. Translating at the source would have meant rewriting every message call and would have changed texts that tests and logs compare. The interface therefore translates the finished English text with a catalog keyed by the English template, and a test fails for any message literal without a German entry. The rejected alternative, a pattern list for only the messages seen on one PC, would have left every rarer message in English.

## 0.17.35 (2026-10-28)

**Scope marks are accepted only by recipes that serve both scopes.** Inno Setup adds "(Aktueller Benutzer)" and similar marks only when the user may choose the install scope, and such installers need per-user arguments anyway. A recipe without `currentUserInstallerArguments` therefore still requires the exact name, so a product that registers as "Name (64-bit)" cannot be claimed by a recipe for a different build. The Nax-Notepad recipe no longer marks its public repository as private, so its releases are read without the GitHub token.

## 0.17.34 (2026-10-28)

**Per-user Inno Setup registrations are matched with their scope mark.** Inno Setup installers that let the user choose the install scope append the scope and bitness to the registered name in the setup language, for example "Nax-Notepad (Aktueller Benutzer)". The repository recipe compared names exactly, so such an installation showed no verified source. The matcher now removes only these marks (English and German, as Inno Setup's message files write them) before it compares the name; any other parenthesized suffix still does not match.

**Installers that support both scopes update each installation in its own scope.** Nax-Notepad and Nax-TaskManager install per user or for all users. Their recipes only carried per-user arguments, so an all-users installation was reported as "newer version known, not applicable". The recipes now pass `/ALLUSERS` with elevation for an all-users installation and `/CURRENTUSER` without elevation for a per-user one, so an update never moves an installation to the other scope. Nax-StartMenu has a recipe as well. Its installer stops and restarts the menu itself, so the recipe lists no processes to close.

## 0.17.33 (2026-10-28)

**The Python install manager from python.org is recognized.** Python publishes its install manager through the Microsoft Store and as an MSIX that it signs itself. Only the Store package was trusted, so runtimes managed by the python.org package failed with "install manager not installed". The python.org family (`PythonSoftwareFoundation.PythonManager_3847v3x7pw1km`) is now trusted when it carries its own publisher signature: the family name is derived from the exact publisher name, and Windows validated the package signature at install.

## 0.17.32 (2026-10-28)

**One Store app no longer has its own update path.** A special path read one publisher's own update manifest and bound extra processes for a single Store app. It was removed by the owner's decision, and that app is now checked by the generic Store path like every other Store app. The generic path now also marks the case in which the catalog lists a newer package but the Store offers nothing for this installation, so the details explain why no update is shown.

**The must-never-happen checklist is part of the repository.** `CHECKLIST.md` lists what Nax-Updater must never do, and every release report marks each item as verified by a named test or as not verified.

## 0.17.31 (2026-10-28)

**A download link read from a second page no longer counts as naming the version.** A recipe that reads its link from a download page fills the link's named groups after the version is built, so such a page could overwrite the version parts the URL is built from with older values, and a correctly signed older installer would have run without the version check. A signature-only URL now counts as tied to the version only through an exact `{version}` or `{version_}` placeholder, or through version parts that the download-page pattern does not capture. No shipped recipe was affected.

## 0.17.30 (2026-10-27)

Fixes from the release review of 0.17.29. Each finding was confirmed in the source, by a probe or against live data before it was changed.

**A signature-only installer must declare the approved version.** A signature proves the publisher, not the version. PotPlayer downloads a "Latest" file whose URL names no version, and Java 8 takes its version from one page and its download link from another, so a lagging download could run an older or different build silently. When the URL does not name the version, the installer's own version resource must now match (PotPlayer's page lists 261021 and its installer declares 26.10.21.0; Java 8u511 declares 8.0.5110.33). A cached signature-only installer is never reused.

**An update across a major version is recognized by its identity.** The correlation key of a versioned display name ("7-Zip 24.09" becoming "7-Zip 25.01") changes with the major version, so a successful update was reported as not reaching its target. The installed application is now also matched by its unchanged inventory identity.

**A journal write failure no longer loses an outcome or ends the app.** A locked or full disk while saving the final journal entry threw out of the transaction after the installer had already succeeded. The outcome is now kept with a warning, an update whose journal cannot be started does not run, and the update and driver handlers catch unexpected exceptions instead of ending the process.

**A refusal before the start is recorded as such.** When an application was reopened after closing, or the verified payload was missing or changed, the executor refused to start, but the transaction was recorded as needing attention and warned at every start. Such refusals are now failures before any change, and a known failure is reported again at startup only if it turned out to have succeeded.

**Only a refused start counts as a canceled UAC prompt.** An installer that ran and returned its own ERROR_CANCELLED (1223) was recorded as never started, so nothing rechecked it. Only a start that Windows refused now counts as "not started".

**Mirror redirects require a published hash.** Without a hash, a redirect could have delivered a correctly signed installer from any HTTPS host.

**Packaging refuses file-version decreases and repeated versions.** Windows Installer skips a file whose version is lower than the installed one and then removes the old copy, which is how release 0.17.25 lost a DLL. Every DLL and EXE is now compared with the previous release, and an already released version number is refused.

**Live tests separate missing preconditions from defects.** An integration check is skipped when its package is not installed, an exhausted GitHub quota is reported as inconclusive, and the process-lifetime test starts its console copies through conhost, because Windows 11 hands console programs started from the desktop to Windows Terminal, which runs them in a job.

Not changed: a machine-wide transaction lock for several Windows users, driver archives with files in subfolders, cache limits for driver packages, and the self-update recipe (which stays non-installable).

## 0.17.29 (2026-10-23)

Fixes from the audit of 2026-10-22. Each finding was confirmed in the source or against live data before it was changed.

**WinRAR is read from the installer file names.** RARLAB changed its download page again on 2026-10-22: the language now sits in its own table cell and every link says "64-bit version". Labels have changed three times, but the file names have not (`winrar-x64-730b1d.exe` is the German 7.30 beta 1), so the version, the beta number and the language code are now read from the file name alone. German is `d`, which is distinct from Danish `dk` and Brazilian `br`.

**Recovery no longer accepts an unchanged version as proof of a repair.** The normal transaction path already required a successful execution for a same-version Chocolatey repair, but recovery after a restart still accepted the matching application version. The journal now records the Chocolatey targets, and recovery checks Chocolatey's own records for them.

**GitHub sources keep their channel and need no installer to confirm an older release.** An installed prerelease fell back to the stable "latest" release whenever its channel listing was empty or unreadable, and a release without a matching installer was an error even when it was older than the installation. The prerelease channel now never falls back to stable (an unreadable channel is reported as a failed check), and a release that is not newer settles the app without an installer.

**The update list and its details follow a running update.** The update list could not be reopened from the application view while a change ran, and the details panel kept the state from when the row was selected. Both now follow the live state.

**A queued Store update no longer claims a hash and signature check.** Its verification text now names Windows' own Store queue item for the exact package family.

**Verified installers are deleted after a successful update.** The download cache had grown to 9.3 GiB of app installers for versions installed long ago (27 versions for the Electron update feeds alone). After a verified successful update, that update's installer and its empty folders are deleted. Driver packages (2.8 GiB) stay, because an older driver installer can matter for a rollback.

Not done from the audit's suggestions: a per-operation history, batch totals with a retry action, separating driver checks from the application scan, recipe validation at load time, and a coverage filter.

## 0.17.28 (2026-10-21)

**WinRAR follows the installed channel and RARLAB's new link labels.**
RARLAB's download page now labels its links "English (64-bit x64)" instead of "English" and lists the 7.30 beta 1 table before the 7.23 release table. The check required the old label and failed for every WinRAR installation. It now accepts both label forms, ignores ARM64 and 32-bit links, and chooses the highest matching x64 build instead of the first one.

A beta installation (display name "WinRAR 7.30 Beta 1") follows the beta line and final releases, and a final installation is offered final releases only. WinRAR registers beta n as x.yy.n and a release as x.yy.0, so a plain version comparison would never offer 7.30 over 7.30 beta 1 (7.30.0 is lower than 7.30.1). Releases therefore rank above every beta of the same version.

## 0.17.27 (2026-10-18)

**A staged rollout that has not reached this PC is shown as current.**
CurseForge 1.324 is being released to 75 % of installations; this PC's place is 90.4 %. It was listed as "Gestaffelte Freigabe · ab 91 %" and counted among known newer versions. The owner's rule: a version not released to this PC is no update for it. Such a result is now Current, the held version and the percentage at which this PC is included appear only in the details, and it still settles the app against lower catalogs.

The 0.17.25 GitHub release (upgrades lost `NaxUpdater.Core.dll`) was deleted; its tag remains.

## 0.17.26 (2026-10-18)

**0.17.25 upgrades lost NaxUpdater.Core.dll; packaging no longer overrides versions.**
0.17.25 passed `-p:Version` to the whole build to fix the review's version finding. That also renumbered `NaxUpdater.Core.dll` from 1.0.0.0 to 0.17.25.0. On upgrade, Windows Installer kept the installed DLL as the "newer" file, then removed it with the old product, so upgraded installs could not start (fresh installs were complete). The version guard stays: packaging refuses a `-Version` that differs from the project and checks the published exe. The release check now compares the installed files with the published ones instead of only counting them.

## 0.17.25 (2026-10-18)

Fixes from the 2026-10-18 code review; each was confirmed in the source before changing it.

**One operation gate for every change.** Uninstall did not check for a running update and did not take the transaction lease, so a removal could start during an update, and whichever finished first released the other's busy state. Changing the language restarted the app, closing the host of a running installation. Now removals, updates and driver installs share one gate, removal takes the lease, and the language restart and window close wait for the gate.

**A failed same-version Chocolatey repair is no longer a success.** The installed version already equals the target before the repair runs, so a canceled UAC prompt, exit code 1603, or a record that did not change all ended as "succeeded". Only a successful execution proves a repair; real version advances keep their recovery (an installer error after the target was reached still counts).

**Chocolatey wrapper routes pass validation.** The plan compared the wrapper's version (nodejs 9.0.0) with the payload version the app was offered (nodejs.install 2.0.0) and turned valid updates into errors whenever the two numbers differed. The plan now names both packages; after `choco` exits, both records must match, and a missing record is a failure.

**Access denied from the desktop shell keeps the current window.** The relaunch fallback did not catch `UnauthorizedAccessException`, which a restricted session raises.

**Packaging cannot label a release with a version the app does not carry.** `-Version` must equal the project version, and the published exe is checked. (0.17.25 also passed it to the build; see 0.17.26.)

**WinRAR 7.30 Beta 1 keeps its shell extension.** Name matching stripped "7.23.0" but not "7.30 Beta 1", so the MSIX shell extension stopped attaching to WinRAR. Prerelease labels (alpha, beta, RC, preview) are now part of the version suffix. This was the "known WinRAR failure" in every release since; behind it, live smoke checks had pinned past machine state (DeepL 26.8.2, Nextcloud 34.0.3, Intel chipset 10.1.20658.8883). Those now check the shape, the full smoke run passes again, and the release script stops on any smoke failure.

Not done from the review's suggestions: a per-operation history, a download cache view, and catalog validation at load time.

## 0.17.24 (2026-10-14)

**Orphaned bundle registrations are recognized as superseded.**
On 2026-10-13 a program ran the Visual C++ 2013 12.0.30501 installer. Its log shows both packages as "Obsolete" (12.0.40664 was installed), so it installed nothing but still registered "Microsoft Visual C++ 2013 Redistributable (x64) - 12.0.30501". The runtime files are 12.0.40664. That entry was shown as "newer version known, not applicable". An entry is now settled when a current sibling of the same name family (name without its trailing " - version") is installed at or above the version offered for it.
Rejected: uninstalling the orphan automatically (removal always needs the user's explicit confirmation), and matching families without the trailing version (too broad; "Some App" 1.0 and 2.0 could be different products).

**The update action column is 130 px**, because "Aktualisieren" plus the button padding did not fit in 100 px.

## 0.17.23 (2026-10-14)

**A stalled Store item no longer holds up Update All.**
PowerShell's Store update was accepted at 08:34:14, reported "DownloadingProduct, 0 of 0" once and never moved; Delivery Optimization had no job for it. Nax-Updater waited up to 20 minutes per Store item regardless. Now an item with no change in state or progress for 3 minutes is released and reported with its reason; it stays in the Store queue. The same item later finished on its own: the Store stayed idle until 08:48:24 (no deployment operation reached Windows before then), then downloaded 74.6 MB in 4 seconds and installed 7.6.7.0, which confirms that releasing the wait loses nothing.
Rejected: canceling the Store item (Windows owns it, and it may still finish), and a shorter overall timeout (large packages legitimately take longer while progressing).

## 0.17.22 (2026-10-14)

**The lists stay usable while updates run, and each row shows its own state.**
During "Alle aktualisieren" the whole update list was disabled: greyed out, not scrollable, and the only progress was one line in the status bar. Now only the actions are locked; each row moves through queued, preparing, closing, installing, verifying and its outcome, and outcomes stay visible after the closing rescan until the next manual scan.
Rejected: auto-scrolling to the running row, because it would fight the user while they read other rows.

**AusweisApp's signer pin moved to "Governikus Software GmbH".**
AusweisApp 2.6.1 is signed by Governikus Software GmbH (Bremen, HRB 18756 HB, EV certificate issued 2026-10-12) instead of Governikus GmbH & Co. KG (HRA 22041 HB). Governikus's imprint lists Governikus Software GmbH with exactly that register number as part of its restructured group, and the release and its digest come from Governikus's own repository. The update had failed safely on the old pin; a signer change is never accepted automatically.

## 0.17.21 (2026-10-12)

**NVIDIA series IDs are read from NVIDIA, not hardcoded.**
RTX 50 cards were checked with series ID 120, which is NVIDIA's RTX 30 series. That list ended at 616.56 and did not contain the installed 616.92, while the RTX 50 list had 617.42. The ID is now read by name ("GeForce RTX 50 Series" = 131) from `lookupValueSearch.aspx?TypeID=2`, so RTX 20 to 50 desktop cards each get their own list. Notebook GPUs stay without a verified catalog because their packages differ.

**Held updates get short, specific labels.**
"Gestaffelte Freigabe · ab 91 %" replaces a five-line badge, and driver rows read "Treiberupdate verfügbar · im Treiber-Bereich" with the driver version (only when it uses the package's version scheme; Intel and Realtek package and INF versions are not comparable). Per-source results in the details panel use the same labels.

**The packaging script's smoke step must not be trusted blindly.**
The local script reports any smoke failure as the known WinRAR assertion; a new NVIDIA fixture failure was hidden behind that message. Every release now reads the actual exception line.

## 0.17.20 (2026-10-12)

**Staged rollouts are decided per installation, exactly like the app's own updater.**
CurseForge 1.323 was published with `stagingPercentage: 25`. CurseForge's own log showed "Staging percentage: 0.25, percentage: 0.9036619034371483" for this PC's `.updaterId`, so its updater withheld the release. Nax-Updater now reads the same ID and applies electron-updater's rule.
Rejected: waiting for 100 % (withholds updates the app itself would install), and ignoring rollouts (delivers builds the publisher is still testing on a small group). The installed-metadata provider had been ignoring rollouts entirely; it now follows the same rule.

**A held rollout settles the app like "current".**
Otherwise WinGet or Chocolatey could deliver the release the publisher is still holding back.

## 0.17.19 (2026-10-12)

**Signature-only downloads for publishers that publish no hash.**
Approved by the owner for IDM, NVIDIA App, PDF-XChange PRO, PotPlayer, GOG Galaxy, Java 8 and Snagit. The exact Authenticode publisher is pinned (PDF-XChange signs as "TRACKER SOFTWARE PRODUCTS (CANADA) LIMITED"; GOG's name contains two spaces), the download must be HTTPS from the recipe's hosts, and drivers are excluded.
Rejected for MobaXterm: its MSI needs an unsigned external `.dat` cabinet the signature does not cover, so it stays on WinGet. Spotify stays on WinGet because it has no official version source.

## 0.17.18 (2026-10-12)

**A local source library instead of searching at run time.**
`update-providers.json` records each app's official version source, download, hash and signer (19 apps in this release), each verified with a real download. Recipe options grew from real cases:
- `architecture: neutral`: FileBot's x64 MSI installs 32-bit launchers.
- `alwaysElevate`: Kodi registers per user but installs to Program Files.
- `stayOnInstalledMajor`: OpenSSL and Snagit major lines.
- `allowMirrorRedirects`: LibreOffice mirrors, accepted only with a matching hash.
- `privateRepository`: Nax-* apps, whose token is sent only to `api.github.com`.
- `releaseTagPrefix` with underscores to dots: Inno Setup `is-7_1_0`.

Notice only, no recipe: VMware (Broadcom login), SAP GUI (S-user download), Uyap (unsigned, no hash), Kyocera tools. Nax-Updater's own recipe is not installable from Update All, because the update would close the running updater.

## 0.17.17 (2026-10-12)

**Source order: official site > Store / GitHub / GitLab > WinGet > Chocolatey.**
Set by the owner. Node.js 26.11.1 was on nodejs.org for days while Chocolatey's wrapper still pinned 26.11.0; catalogs lag publishers. GitHub releases moved to their own authority (250) below official sites, and Chocolatey-installed apps no longer get an exclusive Chocolatey route. The first "current" answer settles the app.

## 0.17.16 (2026-10-12)

**Cache Store "no update" answers for 6 hours.**
Slow full scans came from slow native searches inside Microsoft's Store service (3.5 to 7.7 s per search in the Store/Operational log, against 1.3 s normally). WinGet, DNS (14 to 21 ms) and cold services were ruled out with measurements. Only "no update" is cached, keyed by package family, installed version and catalog version, so a new release or a changed install is checked again. The second full scan went from 9.8 s to 5.6 s.

**Chocolatey feed: 8 s per attempt and one retry on a fresh connection**, because single stalled connections were timing out whole checks.

## 0.17.15 (2026-10-10)

**Reconnect once when the WinGet COM server exits.**
Installing a fresh `Microsoft.Winget.Source` package makes `WindowsPackageManagerServer` exit ("Server shutting down after exit event signaled"), which failed all 45 WinGet checks with `RPC_S_CALL_FAILED`. Only the two "server gone" RPC errors are retried.

**A vanished updater feed is "not supported", not "failed".**
Upgrade Sync's GitHub repository no longer exists; the app's own updater gets the same 404, so it is not a Nax-Updater error.

## 0.17.14 (2026-10-09)

**Chocolatey dependency pins are respected.**
A wrapper such as `nodejs` pins its payload `nodejs.install`; the payload's update is offered only through the wrapper, and after `choco` exits 0 the installed version must match the target.

**WinGet `--location` quoting doubles trailing backslashes**, because `C:\Program Files\LibreOffice\` broke msiexec's `INSTALLLOCATION`.

## 0.17.13 (2026-10-05)

**Renamed to Nax-Updater.**
Product, install folder and executable carry the hyphen; internal IDs, data folders, User-Agent and release asset names stay `NaxUpdater` so existing installs, settings and the self-update recipe keep working.

## 0.17.11 and 0.17.12 (2026-10-02)

- **Chocolatey-installed apps are updated through Chocolatey**, using its ownership records (`.chocolatey\<id>.<ver>\.registry`), so its package state stays consistent.
- **Nextcloud follows its own update server and channel** from `nextcloud.cfg` (beta users get release candidates). Release candidates register as 34.0.9x, so GitHub tags are never compared.
- **Fallback catalogs cannot override a producer's "current".** Chocolatey offered Node.js 26.x over a Node.js 22 LTS that nodejs.org confirmed current on its line.
- **Each manufacturer driver request is capped at 10 s**, so one slow site fails only its own driver.

## Earlier releases (0.4 to 0.17.10)

- **Drivers have their own view and are never in "Alle aktualisieren".** Manufacturer sources are queried directly, not Windows Update. After a bad GeForce driver, the owner applies driver updates individually.
- **Python install manager runtimes update through the manager itself** (`pymanager install --update`), never with python.org installers.
- **Store updates go through the native Store queue with exact package identity**; a queued Store item always wins over other sources, so deployments are never duplicated.
- **Running apps are closed only by path-bound process lists from a fresh plan**, never by name alone.
- **Producer sources first, WinGet as fallback; community catalogs never override producers** (September 2026).
- **Language filtering was removed**: installers keep the installed language where the source supports it; Firefox never falls back to English.
- **Single instance** (0.17.4), and machine-scope WinGet updates elevate with UAC.
- **Release candidates that GitHub marks as latest are skipped** (0.17.7) unless the recipe follows the installed prerelease line.
