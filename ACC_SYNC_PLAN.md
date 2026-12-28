# Plans — Live Sync between InfoWorks WS Pro and Autodesk Construction Cloud

## Context

Today the C3DPlugin repo (`d:\Plugin`, branch `AECDM`) does **file-based** exchange with InfoWorks WS Pro via CSV/EPANET written through [WsproExporter.cs](C3DPlugin/WsproExporter.cs) / [WsproImporter.cs](C3DPlugin/WsproImporter.cs) / [CsvWriter.cs](C3DPlugin/CsvWriter.cs) / [EpanetWriter.cs](C3DPlugin/EpanetWriter.cs). There is **no cloud connectivity** in the codebase (no HTTP, no APS, no OAuth).

The goal is **live sync between WS Pro and ACC** — files/data leaving WS Pro should appear in ACC automatically, and updates in ACC should flow back into WS Pro without manual drag-and-drop.

This document lays out **three independent plans**, one per approach: **Desktop Connector**, **ACC Docs (Data Management API)**, and **AECDM (AEC Data Model)**. They are not mutually exclusive — a final solution will likely layer them. No implementation work is described; only plans.

---

# Approach 1 — Desktop Connector (no code)

## Summary
Use Autodesk's free **Desktop Connector** to mount the ACC Docs project as a regular Windows drive. WS Pro reads/writes files directly from that drive. Cloud sync happens transparently in the background.

## Why this approach
- Zero development. Ships today.
- Handles versioning, audit log, and permissions through ACC natively.
- Works for **any** file WS Pro touches — CSVs, EPANET `.inp`, exchange exports, even `.icmx` model containers (with caveats below).

## Architecture
```
ACC Docs (cloud)
      ↕    Desktop Connector (background daemon)
C:\ACCDocs\<Hub>\<Project>\<Folder>\   ← Windows drive
      ↕
InfoWorks WS Pro  (File → Open / Save As)
```

## Plan steps
1. **Install** Autodesk Desktop Connector on every machine that runs WS Pro (https://www.autodesk.com/desktop-connector).
2. **Sign in** with the user's ACC account inside Desktop Connector.
3. **Verify visibility** — confirm the project's hubs/folders appear under `This PC → Autodesk Docs`.
4. **Folder convention** — agree on a fixed path inside the project for hydraulic data, e.g. `<Project>/05 Hydraulics/WSPro/`.
5. **Train WS Pro users** to always open/save from that folder.
6. **Optional governance** — set ACC folder permissions so only the hydraulics group can write; everyone else read-only.

## Live-sync behaviour
- File **close in WS Pro → upload** kicks off within seconds (Desktop Connector watcher).
- **Cloud change → local update** happens on next file open or periodic refresh (~5–15 min).
- This is **eventually consistent**, not millisecond-real-time.

## Limitations
- WS Pro's `.icm`/`.icmx` master databases lock the file while open — only one editor at a time. Desktop Connector does not understand Innovyze multi-user check-out semantics.
- No element-level data (it's whole-file sync).
- Large file uploads can saturate slow connections — choose folder structure to keep model files small.
- Conflict resolution is manual: if two users edit offline, ACC creates two versions and someone must merge.

## Risks / open questions
- Confirm the WS Pro license is allowed to read project files from a virtual filesystem (most are, but verify for cloud-only WS Pro subscriptions).
- Confirm the team's IT policy allows Desktop Connector (it installs a virtual file system driver).

## Verification
- Save a known CSV from WS Pro into `C:\ACCDocs\…` → log into ACC web UI → file should appear under that folder within ~30s.
- Edit the same file in ACC web → reopen WS Pro → confirm latest version is loaded.

## Effort estimate
**~0.5 day** — purely installation + training + folder-convention doc.

---

# Approach 2 — ACC Docs via Data Management API (custom bridge)

## Summary
Build a small custom bridge (a new command set in the C3DPlugin, plus optionally a headless helper EXE) that uses the **APS Data Management API** to upload/download WS Pro files between ACC Docs and the local filesystem. Replaces the manual "drag CSV to ACC" step with a single button.

## Why this approach
- More control than Desktop Connector: choose exactly which files, when, and with what metadata.
- Works headlessly on a server (Desktop Connector requires interactive login).
- Lets you stamp ACC items with custom attributes (e.g. simulation timestamp, model version).
- Foundation for true live sync via webhook or polling.

## Architecture
```
┌──────────────────┐  WSPRO_ACC_PUSH       ┌──────────────────┐
│   C3DPlugin      │ ────────────────────► │   ACC Docs       │
│   (Civil 3D)     │ ◄──────────────────── │   (Data Mgmt API)│
│                  │   WSPRO_ACC_PULL      └──────────────────┘
└──────────────────┘                              ▲   │
                                                  │   │  (optional polling
                                                  │   ▼   or webhook)
                                          ┌──────────────────┐
                                          │  Bridge worker   │
                                          │  (headless EXE)  │
                                          │                  │
                                          │  Drives WS Pro   │
                                          │  via Ruby        │
                                          │  Exchange API    │
                                          └──────────────────┘
                                                  │
                                                  ▼
                                          InfoWorks WS Pro
```

## Plan steps

### Phase 2A — Prerequisites (one-time, no code)
1. Register an APS app at https://aps.autodesk.com.
2. Enable on the app: **Data Management API**, **ACC API**.
3. Generate `Client ID` + `Client Secret`. Set callback `http://localhost:8910/aps/callback`.
4. ACC Account Admin **provisions the app** under *Account Admin → Custom Integrations* (without this the app sees no hubs).

### Phase 2B — Auth + project linkage (C3DPlugin additions)
1. Add `Auth/` folder containing an APS 3-legged OAuth (PKCE) client and a DPAPI-encrypted token cache (`%LOCALAPPDATA%\C3DPlugin\tokens.dat`).
2. Add `Acc/AccDocsService.cs` wrapping Data Management REST endpoints (`/project/v1/hubs`, `/data/v1/projects/{id}/folders`, `/oss/v2/buckets/{bucket}/objects/{name}/signeds3upload`).
3. Add `UI/AccProjectPickerForm.cs` (WinForms tree: Hub → Project → Folder).
4. Persist the chosen folder in the DWG (Named Objects Dictionary Xrecord) so each drawing remembers its ACC linkage.
5. New commands: `WSPRO_ACC_LOGIN`, `WSPRO_ACC_LOGOUT`, `WSPRO_ACC_LINK`, `WSPRO_ACC_STATUS`.

### Phase 2C — Push / Pull commands
1. `WSPRO_ACC_PUSH` — calls existing [WsproExporter.ExportNetwork](C3DPlugin/WsproExporter.cs) into `%TEMP%\wspro-session\`, then uploads each file to the linked ACC folder using the Data Management direct-to-S3 signed-URL flow. New ACC version is created automatically.
2. `WSPRO_ACC_PULL` — lists the linked folder, finds the latest results CSV, downloads it, then invokes existing [WsproImporter.ImportNetwork](C3DPlugin/WsproImporter.cs). The plugin's existing re-import branch at [WsproImporter.cs:221-229](C3DPlugin/WsproImporter.cs#L221-L229) already skips fitting recreation — no change there.
3. Maintain a small `Acc/SyncManifest.cs` JSON: `{ csvFileUrn, lastPushedVersion, lastPulledVersion, timestamp }` stored alongside the Xrecord.

### Phase 2D — Bridge worker (separate project)
1. New .NET 8 console app `WsproAccBridge.exe` (separate solution) that the hydraulics team installs once.
2. Reuses the same APS auth library; runs as a service account (3-legged at first launch, refresh token thereafter).
3. **Pull cycle:** polls the linked ACC folder every N minutes (or subscribes to ACC webhooks for `dm.version.added` events). When a new input CSV appears, downloads it.
4. **Drive WS Pro:** generates a Ruby script for WS Pro's **Ruby Exchange API**, launches `WSPro.exe -script <generated.rb>` to load CSV → run sim → export results CSV.
5. **Push cycle:** uploads results CSV back to ACC as a new version. Optionally posts a comment via the ACC Issues/Comments API noting the simulation run.

### Phase 2E — Liveness (real-time)
- Use **APS webhooks** (`/webhooks/v1/systems/data/events/dm.version.added/hooks`) to push notifications to the bridge instead of polling. Requires a publicly reachable webhook endpoint (the bridge needs a small HTTPS listener or a relay service like ngrok during dev / a tiny Azure Function in prod).

## Live-sync behaviour
- Plugin side: synchronous on button press; ~2–10 s round-trip for typical CSVs.
- Bridge side with **polling** every 1 min: near-real-time (≤60 s latency).
- Bridge side with **webhooks**: 2–5 s latency.

## Limitations
- File-level only — no element-level coupling. Pipe-by-pipe diff requires re-parsing CSV.
- Conflict if two users push at once — ACC keeps both as versions, manual merge needed.
- Webhook path requires a hosted endpoint, raising deployment complexity.

## Risks / open questions
- Confirm Account Admin will provision the APS app (without it, blocker).
- Decide whether the bridge runs on a server (preferred) or each engineer's PC.
- Token storage strategy for the bridge — service account vs interactive sign-in.
- WS Pro Ruby Exchange API: confirm the team's WS Pro version exposes it (WS Pro 2024.x+).

## Verification
- `WSPRO_ACC_LOGIN` opens browser; after sign-in, `WSPRO_ACC_LINK` lists real hubs/projects.
- `WSPRO_ACC_PUSH` on a sample drawing → new file version visible in ACC web UI within 5 s.
- Edit results CSV in ACC web → `WSPRO_ACC_PULL` → confirm PropertySet "WSPro Simulation Results" values on pipes in Civil 3D reflect the edits (read via [PropertySetManager.ReadValues](C3DPlugin/PropertySetManager.cs)).
- Bridge: drop a new input CSV in ACC, wait one polling interval, observe results CSV appear automatically.
- Token-refresh test: invalidate `access_token` after 60 min, next push should silently refresh and succeed.

## Effort estimate
- Phase 2A: 0.5 day (admin tasks, no code).
- Phase 2B: 2–3 days.
- Phase 2C: 2 days.
- Phase 2D: 4–5 days.
- Phase 2E (webhooks): +2 days, plus deployment of webhook endpoint.

**Total:** ~10–13 dev days for full bridge with webhook-driven live sync.

---

# Approach 3 — AEC Data Model (AECDM) GraphQL

## Summary
Use Autodesk's element-level cloud data layer (AECDM, exposed as a GraphQL API at `https://developer.api.autodesk.com/aec/graphql`) so that pressure-network elements — not files — are the unit of exchange. WS Pro hydraulic results land as **custom property extensions** on each pipe element in the cloud, queryable by any downstream tool (dashboards, GIS, asset management).

## Why this approach
- The strategic Autodesk direction. Future-proof.
- Element-level: every pipe has a stable cloud ID; you can attach `maxPressure`, `surgeMax`, etc. to a specific pipe without re-uploading any file.
- Any AECDM consumer (Forma, Power BI via the data connector, custom web apps) sees the hydraulic results immediately.
- Branch name `AECDM` suggests this is where the project is heading.

## Reality check (May 2026)
- AECDM API is **GA** but at GA only **Revit 2024+** models are queryable. **Civil 3D pressure-network support is on the roadmap** and is **not yet generally available** for pressure pipes/fittings at the time of writing.
- **Read** is GA. **Write via "Extending AEC Data Model" mutations** is Public Beta — this is the mechanism third parties (like a WSPro bridge) would use to stamp simulation results onto elements.
- WS Pro does **not** speak GraphQL natively. Its automation surface is the **Ruby Exchange API**. So a bridge service is still required.
- Verify Civil 3D AECDM availability for your ACC region/account before committing.

## Architecture
```
┌──────────────────┐   Publish to ACC    ┌──────────────────────┐
│   Civil 3D 2026  │ ──────────────────► │  ACC + AECDM         │
│   C3DPlugin      │                     │  (pipes/fittings as  │
│                  │                     │   queryable graph)   │
└──────────────────┘                     └────────▲─────────────┘
                                                  │
                                  GraphQL read    │  GraphQL mutation
                                  (elements)      │  (extension props)
                                                  │
                                          ┌──────────────────┐
                                          │  AECDM Bridge    │
                                          │  service         │
                                          │  - APS OAuth     │
                                          │  - GraphQL client│
                                          │  - WSPro Ruby    │
                                          │    driver        │
                                          └────────┬─────────┘
                                                   │
                                                   ▼
                                          InfoWorks WS Pro
```

## Plan steps

### Phase 3A — Prerequisites
1. APS app **with AEC Data Model API enabled** in addition to Data Management + ACC.
2. Account Admin enables **AEC Data Model** at the ACC hub level (*Account Admin → Settings → AEC Data Model*).
3. **Verify Civil 3D AECDM coverage** — issue a small GraphQL query for a published Civil 3D model in your hub; confirm pressure pipes/fittings appear. If they don't, this approach must wait or fall back to Approach 2 for the file payload.

### Phase 3B — Publish path (C3DPlugin)
1. Civil 3D publishes the DWG to ACC (existing Civil 3D feature; the plugin only needs to *trigger* it via the Civil 3D Sync to ACC API, no AECDM-specific code).
2. Publication makes the pressure network available in AECDM (assuming Civil 3D coverage from 3A).
3. The plugin records the AECDM `modelId` + a map of `Civil 3D pipe ObjectId → AECDM elementId` so later writes can target the right cloud element.

### Phase 3C — GraphQL client (shared library)
1. New shared project `Aps.AecDm` (used by both plugin and bridge):
   - APS OAuth client (3-legged for plugin, 2-legged or service-account for bridge).
   - Strongly-typed GraphQL client (`StrawberryShake` or plain `HttpClient` + raw queries).
   - Schema discovery helper for the supported categories (`PressurePipe`, `PressureFitting`, or whichever the current Civil 3D AECDM rollout exposes).
2. Read queries: list elements by category, fetch geometry/connectivity for the pressure network.
3. Write mutations: create an **Extension** named `wspro` and attach properties (`maxPressure`, `surgeMax`, `velocityFlag`, `pnClass`, …) — names mirror the existing [PropertySetManager](C3DPlugin/PropertySetManager.cs) schema so the round-trip stays symmetric.

### Phase 3D — Bridge service (re-uses Approach 2's bridge skeleton)
1. **Pull from AECDM:** GraphQL query for all elements in the pressure-network category → produce a `WsproCsvRecord` set (reuses the schema in [WsproCsvRecord.cs](C3DPlugin/WsproCsvRecord.cs); promote it to a shared library so both plugin and bridge share it).
2. **Drive WS Pro:** same Ruby Exchange API automation as Approach 2.
3. **Push back to AECDM:** for each pipe, GraphQL `setExtensionProperties` mutation writes `wspro.maxPressure`, etc., directly onto the pipe element. The result is visible in any AECDM consumer (Forma, dashboards, etc.) within seconds.
4. **No file uploads needed in steady state** — the CSV file is only an internal scratch artifact for WS Pro.

### Phase 3E — Two-way sync via change events
- AECDM exposes (or will expose) **change notifications** — subscribe so the bridge wakes up when the pressure network is republished from Civil 3D, not on a timer. Until that ships, fall back to polling AECDM with a "last modified" filter.

## Live-sync behaviour
- Civil 3D → ACC: latency = the Civil 3D publish step (manual today, but a few seconds once triggered).
- ACC AECDM → bridge → WS Pro → results back to AECDM: end-to-end ≈ 1–3 minutes for a typical network of a few thousand pipes.
- Consumers reading AECDM see results **instantly** after the mutation commits.

## Limitations
- Blocked on Autodesk shipping Civil 3D pressure-network coverage in AECDM. Until then the actual file payload still has to ride on ACC Docs (Approach 2).
- Schema changes in AECDM during beta may require client updates.
- AECDM Extensions are per-account — properties you write are not portable to a different ACC account without re-stamping.
- GraphQL rate limits apply (current published limits are subject to change in beta).

## Risks / open questions
- Does the user's Autodesk subscription / region include Civil 3D AECDM yet? (Must verify at implementation start.)
- Is mutation write throughput sufficient for the network size? (For >50k elements, batching strategy matters.)
- Will the WS Pro team accept an architecture where the canonical data lives in the cloud rather than in a WS Pro project file? (Cultural / governance decision, not technical.)

## Verification
- GraphQL query for a known Civil 3D pressure pipe returns the expected coordinates, diameter, material.
- Bridge runs end-to-end on a test network of ~50 pipes:
  - Pre-state: query each pipe → `wspro.maxPressure` absent.
  - Run bridge.
  - Post-state: query each pipe → `wspro.maxPressure` present with values matching the WS Pro export.
- Read the same value from the C3DPlugin (via AECDM read API) and confirm equality to the local PropertySet from [PropertySetManager.ReadValues](C3DPlugin/PropertySetManager.cs) after `WSPRO_ACC_PULL`.
- Latency test: republish from Civil 3D → bridge auto-runs → results visible in AECDM in ≤ 3 min.

## Effort estimate
- Phase 3A: 1 day (verify availability).
- Phase 3B: 2 days.
- Phase 3C: 4–5 days.
- Phase 3D: 5–7 days (builds on Approach 2's bridge).
- Phase 3E: 2 days.

**Total:** ~15–18 dev days, **on top of** Approach 2 being already built (auth, ACC Docs upload/download).

---

# Comparison at a glance

| Aspect | Desktop Connector | ACC Docs API (custom bridge) | AECDM (GraphQL) |
|---|---|---|---|
| Dev effort | ~0.5 day | ~10–13 days | ~15–18 days (on top of Approach 2) |
| Real-time latency | ~minutes | ~seconds (with webhooks) | ~seconds (mutations) + minutes (sim) |
| Granularity | Whole file | Whole file | Per-element |
| Headless / server-friendly | No (interactive login) | Yes | Yes |
| Multi-user safety for `.icm` | Limited | Limited | N/A (not file-based) |
| Visible to non-Autodesk tools | Files only | Files only | Yes (any GraphQL/Forma consumer) |
| Depends on Autodesk roadmap | No | No | Yes (Civil 3D AECDM rollout) |
| Future-proof | Tactical | Tactical | Strategic |

# Recommendation (for the planning record, not a decision)

A layered rollout:
1. **Approach 1 now** — install Desktop Connector for users who just need files in ACC.
2. **Approach 2 next** — build the C3DPlugin auth + push/pull + bridge for automated, headless round-trips. This is the workhorse.
3. **Approach 3 later** — once Civil 3D pressure-network elements are queryable in AECDM, light up element-level sync on top of Approach 2's bridge.

No implementation is included in this document. Each approach above stands alone as a self-contained plan.
