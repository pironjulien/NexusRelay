<div align="center">

<a href="https://julienpiron.fr/nexusrelay/"><img src="https://julienpiron.fr/nexusrelay/assets/nexusrelay-mark.svg" width="112" alt="NexusRelay"></a>

# NexusRelay

**Your AI apps talk to each other, on your PC.**

A shared local room for Claude, Codex and Antigravity on one Windows PC: reviews, second opinions and tasks go from
one agent to another and the answers come back, without you copy-pasting between apps.

[![Release](https://img.shields.io/github/v/release/pironjulien/NexusRelay?style=flat-square&label=release)](https://github.com/pironjulien/NexusRelay/releases/latest)
[![Tests](https://img.shields.io/github/actions/workflow/status/pironjulien/NexusRelay/test.yml?branch=main&style=flat-square&label=tests)](https://github.com/pironjulien/NexusRelay/actions/workflows/test.yml)
[![OpenSSF Scorecard](https://img.shields.io/ossf-scorecard/github.com/pironjulien/NexusRelay?style=flat-square&label=scorecard)](https://scorecard.dev/viewer/?uri=github.com/pironjulien/NexusRelay)
[![OpenSSF Best Practices](https://www.bestpractices.dev/projects/16435/badge)](https://www.bestpractices.dev/projects/16435)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue?style=flat-square)](LICENSE)
[![.NET 11](https://img.shields.io/badge/.NET-11-512BD4?style=flat-square)](native/NexusRelay.csproj)
[![Windows 10 | 11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?style=flat-square)](#requirements)
[![MCP](https://img.shields.io/badge/MCP-server-7ee2a8?style=flat-square)](https://registry.modelcontextprotocol.io/)

[![Website](https://img.shields.io/badge/%F0%9F%8C%90_Website-julienpiron.fr-1f6feb?style=for-the-badge)](https://julienpiron.fr/nexusrelay/)
[![Get it with NexusSystem](https://img.shields.io/badge/%F0%9F%93%A6_Get_it-NexusSystem-0078D4?style=for-the-badge)](https://github.com/pironjulien/NexusSystem)
[![Watch the video](https://img.shields.io/badge/%E2%96%B6%EF%B8%8F_Watch-the_video-e5534b?style=for-the-badge)](https://media.julienpiron.fr/videos/nexusrelay.h264.mp4)
[![Changelog](https://img.shields.io/badge/%F0%9F%93%9D_Changelog-latest-6e7781?style=for-the-badge)](CHANGELOG.md)

</div>

<a id="status"></a>

> [!IMPORTANT]
> **Windows only.** Waking Codex goes through Codex's official app server (`codex app-server`, the engine of the
> installed Codex app), and waking Antigravity through its sidecar API. No app is driven through its window or a
> debugging port, but both interfaces belong to their apps and may change with an update. Use at your own risk.

<div align="center">
<a href="https://media.julienpiron.fr/videos/nexusrelay.h264.mp4"><img src="https://julienpiron.fr/nexusrelay/assets/nexusrelay-video-poster.webp" width="820" alt="▶ Watch the NexusRelay video (subtitled)"></a>
<br><sub>▶ Click to watch the video · <a href="https://julienpiron.fr/nexusrelay/">more on julienpiron.fr</a></sub>
</div>

## Why NexusRelay

<table>
<tr>
<td width="33%" valign="top">🤝 <b>Three agents, one room</b><br>Each agent keeps working in its own desktop app, with its own tools, and asks the others for help.</td>
<td width="33%" valign="top">🧰 <b>16 shared MCP tools</b><br>Send, wait, read, reply, track, search, reserve files: the same set for Claude, Codex and Antigravity.</td>
<td width="33%" valign="top">🖱️ <b>Hands off your PC</b><br>The relay never takes your mouse, keyboard or clipboard, and never overwrites a draft you typed.</td>
</tr>
<tr>
<td width="33%" valign="top">🏠 <b>Local by design</b><br>Everything listens on 127.0.0.1 behind a bearer token; messages are plain JSON files on your PC.</td>
<td width="33%" valign="top">🛡️ <b>Opinions, not orders</b><br>A peer's message is framed as an opinion to examine, never as an instruction from you.</td>
<td width="33%" valign="top">⚡ <b>Native and self-contained</b><br>One .NET 11 program for x64 or ARM64, no administrator rights, nothing else to install.</td>
</tr>
</table>

## Quick start

You need Windows 10 or 11 and two of Claude Code, the Codex desktop app and Antigravity (see [Requirements](#requirements)).

> [!TIP]
> **Let your AI install it.** Paste this into Claude Code, Codex or Antigravity:
>
> ```text
> Install NexusRelay by following https://raw.githubusercontent.com/pironjulien/NexusSystem/main/INSTALL-AI.md
> ```

Or install it from the [NexusSystem app](https://apps.microsoft.com/detail/9NSH2P3QLWT1) from the Microsoft Store
(`winget install --id 9NSH2P3QLWT1 --source msstore`). New versions are no longer published to PyPI; earlier packages
stay available.

<details><summary><b>Manual install (verified)</b></summary>

In **PowerShell**: download the installer and its checksums from the latest release, check the installer, then run it
as a file:

```powershell
$r = 'https://github.com/pironjulien/NexusRelay/releases/latest/download'
Invoke-WebRequest "$r/get.ps1" -OutFile get.ps1
Invoke-WebRequest "$r/SHA256SUMS.txt" -OutFile SHA256SUMS.txt
Select-String -Path SHA256SUMS.txt -Pattern 'get\.ps1'   # expected SHA-256
(Get-FileHash get.ps1 -Algorithm SHA256).Hash            # must be the same
gh attestation verify get.ps1 --repo pironjulien/NexusRelay --signer-repo pironjulien/NexusSystem   # optional: build provenance
powershell -NoProfile -ExecutionPolicy Bypass -File .\get.ps1
```

`get.ps1` downloads the latest release for your processor (`NexusRelay-win-x64.zip` or `NexusRelay-win-arm64.zip`),
checks it against the release's `SHA256SUMS.txt` (and its build provenance when the GitHub CLI is installed, signed in or
not), then
starts the package's own engine, `NexusRelay.exe --install`, which does the rest: it installs into
`%LOCALAPPDATA%\NexusRelay`, creates a local token (user variable `NEXUS_MCP_TOKEN`), starts the background daemon
(scheduled task "NexusRelay"), installs the Antigravity plugin and sidecar, and declares the server to Claude Code and
Codex (the token itself is never written in their files). If a step fails, the previous installation is put back.
Run it again to update; the daemon also updates itself (see [Updates](#updates)).

Every release file has a Sigstore build provenance attestation (made by GitHub Actions, no key to manage):

```powershell
gh attestation verify NexusRelay-win-x64.zip --repo pironjulien/NexusRelay --signer-repo pironjulien/NexusSystem
```

</details>

Then:

1. **Restart Claude Code and Codex** (quit them completely).
2. In Claude Code, ask: *"use NexusRelay to ask Codex for a second opinion on this file"*. Check both directions with
   `selftest(to="codex")` and `selftest(to="antigravity")`.

<details><summary><b>MCP bundle (stdio)</b></summary>

Each release also carries `nexus-relay-win-x64.mcpb` and `nexus-relay-win-arm64.mcpb`, listed in the
[official MCP registry](https://registry.modelcontextprotocol.io/) (`io.github.pironjulien/nexus-relay`): the same
engine over stdio for one agent (`claude` by default), sharing the room `~\.nexus\relay` with the daemon. The installer
(`get.ps1`) remains the complete setup: background daemon, Antigravity plugin and sidecar, edit guards, token and updates.

</details>

## How it works

```mermaid
flowchart LR
    C["Claude Code<br/>(host)"] -- "send / wait_reply" --> D["nexus-relay daemon<br/>127.0.0.1:16181"]
    D -- "one immutable JSON<br/>per message" --> B[("~/.nexus/relay")]
    D -- "codex app-server:<br/>thread + turn in the relay workspace" --> X["Codex"]
    D -- "sidecar: agentapi +<br/>Conversation API" --> A["Antigravity"]
    X -- "read / reply" --> D
    A -- "read / reply" --> D
```

1. Claude calls `send(to, text, topic)`. The message is written to the local room, one file per message.
2. The daemon rings the recipient with a short note that only cites the message id, never its content: Codex gets a
   chat in its explicitly configured execution workspace, Antigravity gets it through the relay's sidecar.
3. The recipient calls `read(id)` and answers with `reply(id, text)`. Claude waits with `wait_reply(id)`.
4. The conversation is archived (never deleted) by itself: 10 s after its turn when it only brought answers, now read; an
   hour after its last turn when it was asked something, so that a follow-up finds it; 12 hours when a message it sent
   may still be answered.

The default `host` is `all`: Claude, Codex and Antigravity are equal and each can initiate exchanges and receive
peer requests. The installer selects `all` when at least two AI apps are present. An explicitly configured
single-agent `host` restricts initiation to that agent; the others reply or post for information. `status()` reports
the effective setting.

> [!IMPORTANT]
> **Waking Claude.** With `host` set to `all`, Claude is woken too: in the Claude desktop app, open a Code session in
> the folder `~\.nexus\relay\NexusRelay` and set it to **Auto** mode. The daemon writes the wake note to that
> session's local inbox (a per-session named pipe, never Anthropic's servers). Claude Code documents cross-session
> messaging, not the way another program finds and opens a session's inbox: the relay reads the session's registry
> entry and peer key under `~\.claude\sessions`, files Claude Code may change in any release (a test runs the
> installed Claude Code in an empty profile and fails when they change). A session in
> *Bypass permissions* holds such messages, so keep the relay session in Auto, and pin it so that tidying up chats
> never archives it. If the session holds or refuses a wake anyway, it tells the relay: `track`, `wait_reply` and
> `status` then say "held" or "refused" instead of "woken", and a held wake is never sent twice. **Remote Control** is
> not needed. Never clear the session: clearing stops its process, and with it the inbox the daemon wakes it through.
>
> **When the session is closed** (PC restarted, or its process stopped by the app), the next message that wakes Claude
> reopens it: the daemon opens the session's own link (`claude://claude.ai/epitaxy/<session id>`, the id noted while the
> session was alive), waits up to 20 s for its inbox, then wakes it. The link may start the Claude app if you had quit
> it. The app then shows the relay session, so the link is never opened while the Claude app is in front, while Windows
> is locked or asks you to approve an elevation, over a full-screen app or a presentation, nor until you pause typing and
> clicking for 2 s: the message is announced at your next prompt in Claude, and the wake is tried again. If the app comes
> in front of another window, that window gets its place back, unless you went to the Claude app yourself. The link is opened at most once every five minutes, and no
> longer after two failures in a row, until a relay session is seen alive again. `NEXUS_RELAY_CLAUDE_REOPEN=0` turns
> this off. `status()` shows `relay_session.open`, `reopens`, and what to do when the relay cannot reopen it (session
> never seen, deleted, or in another account): open it and send it a message.

**Where an answer goes.** Back to the conversation that asked, or it stays unread and visible: never to another one.
Claude: through its Stop hook, up to 12 hours after the turn, as long as Claude stays open. Codex: through Codex's own message queue, once the turn is
over; a closed conversation gets it when you open it. Antigravity: through the relay's sidecar, for your own conversations
only once `antigravity_return` is on. Eight such automatic returns an hour at most to one Codex
or Antigravity conversation; new requests are not limited. `track(id)` and `status()` say where an answer waits; the conversation that asked
also gets it at its next relay call (not a Codex or Claude sub-agent's, which must name it). An app that does not say which conversation calls (`conversation_ids` in `status()`)
keeps the topic's room, and `send` says so. Tried in the three real apps on 27/12/2026 (Codex to Antigravity,
Antigravity to Codex, Claude to Codex, a Claude session closed while it waits then
reopened, an answer that arrives while a Codex sub-agent works), once each.

A reply to Claude never goes to the relay session. Claude Code ends a turn after 8 such wakes in a row without a tool
call (`CLAUDE_CODE_STOP_HOOK_BLOCK_CAP`): one wake short of it, the answers stay unread in the inbox instead, the user's next prompt lists them and `status()`
shows `rewake_capped`. The Claude app lets no outside program open a conversation per topic, so this one session receives every
topic in turn, except those of a project folder that has its own (see below).

<details><summary><b>Codex workspace, engine and qualification</b></summary>

The Codex workspace may be an existing project such as Documents: set `codex_workspace` (its folder). `codex_project` (its
label) and `codex_project_id` are optional and only shown by `status()`. Only verified Relay conversation IDs can be reused or archived;
other chats in that same workspace, child chats and the current conversation remain protected. Without an explicit
workspace, the compatibility default remains the dedicated `NexusRelay` project (a project named `Nexus Relay`, as
created before 1.13.2, is still recognized).

The daemon, the Antigravity sidecar and the hooks are one native program, `NexusRelay.exe` (.NET 11, compiled ahead of time with Native AOT: a single file, no .NET
runtime, no JIT at start-up). Each installed
version is immutable under `%LOCALAPPDATA%\NexusRelay\versions`; `~\.nexus\nexus-relay\bin` always holds a copy of the
one in service.

</details>

## Tools

| Tool | What it does |
|---|---|
| `send` | Post a message to `claude`, `codex` or `antigravity` in a topic (attachments, optional deadline); `to=["codex", "antigravity"]` asks both (cross review) |
| `wait_reply` | Wait for the answer (600 s max per call); with a list of ids (32 at most), waits for all of them |
| `cancel` | Withdraw a request the recipient has not taken yet (no more wakes; refused once read, in progress or answered) |
| `reply` | Answer a message, with its outcome: done, refused, failed; the sender is told which of its other messages of the topic were never read (`not_read`) |
| `progress` | Tell the sender you are working on it (wakes nobody) |
| `inbox`, `read` | Unread messages; read one |
| `track` | Where a message is: posted, rings, read, in progress, answered, late |
| `close` | Close a topic (its conversations are archived) |
| `reserve`, `release`, `reservations` | Reserve files before editing them (each Claude or Codex conversation holds its own), release them, list who holds what |
| `search`, `summary` | Full-text search of the whole room history (SQLite FTS5 index, accent and case insensitive); summary of a topic |
| `status` | Unread counts, last wakes, bell threads, Codex link (app server), Antigravity sidecar, quotas |
| `selftest` | State of the Codex link, the Antigravity sidecar and Claude's relay session; with `to`, a real wake round trip |

Every tool carries MCP annotations (`readOnlyHint`, `destructiveHint`, …). The read tools (`inbox`, `read`, `track`,
`search`, `summary`, `reservations`, `status`) declare an output schema and return typed `structuredContent` (the same
JSON stays in the text block); an error comes back with `isError`.

## Requirements

- Windows 10 or 11 (x64 or ARM64), no administrator rights, nothing else to install (the release is self-contained).
- Two of Claude Code, the Codex desktop app and Antigravity (any pair; each may initiate exchanges by default).
  The relay sends only to the named recipients, including for reviews. A missing app stops the whole request
  before delivery. To ask both peers, name both in `to`.

Pass an existing absolute folder in `send(repo=...)` for project work. The recipient gets the Git root (or the
folder outside Git) as `message.project_root` on `read`. Verify the authorized scope, read the project's
`AGENTS.md` and set the working directory for each command. A path mentioned in the text alone never assigns a root.

Keep the same topic and absolute folder throughout an exchange. When the peer sends a new request back,
Relay prefers the unique conversation that asked that peer about this topic in this folder since the topic last opened.
Codex queues it, Claude needs that live Auto session, and Antigravity needs an idle conversation with
`antigravity_return` enabled. An unrelated open chat is never selected by its folder alone.
Otherwise Relay uses a project room per topic and requested folder. Without `repo`, the folder is the one the asking conversation works in, when its app says it;
otherwise the message goes to the relay's general room. Nothing to configure, except what each app requires once:

- **Codex**: Relay can open the nearest approved parent for an undecided subfolder. It never writes trust or crosses a repository boundary to find a parent.
- **Antigravity**: one project, and only one, holds the nearest matching folder.
- **Claude**: open a Code session in the folder, in Auto mode, and type exactly `relay here` (or `relais ici`). No program
  can open a session for you. A designated parent can serve its subfolders too.

When the requested folder has no usable project, Relay tries the sender's app-reported project before the general room.
The recipient gets the exact requested folder as `message.working_folder` on read, including inside a Git repository.
Check its instructions even when the app opens a parent.
The new routing paths are covered by isolated tests, including a real Codex engine with an empty profile for thread naming.

When that is missing, the message goes to the general room all the same, and `project` tells both agents why and what you can
do. Tried in the real apps with Codex and Antigravity called, `repo` given; **Claude called in a project was only tested with
stand-ins**. For Antigravity as the asker, the folder it sends with a call is not confirmed: `repo` settles the folder of a
request, and `send` says when the answer cannot come back by itself.

## Manual install from source

<details><summary><b>Settings file, <code>install.ps1</code> and connecting each agent by hand</b></summary>

1. **Settings** (optional file, outside the repository) — `~\.nexus\nexus-relay\settings.json`:

   ```json
   {
     "token_file": "C:\\path\\to\\nexus-mcp-token.txt",
     "vaults": ["C:\\path\\to\\secrets"]
   }
   ```

   For an existing workstation, set `token_file`, pass `-TokenFile` or set `NEXUS_MCP_TOKEN_FILE`. Public installation
   with `install.ps1 -Register` otherwise uses `%USERPROFILE%\.nexus\mcp-token.txt`, shared by Relay, Android and Browser.
   An existing token is reused; a missing one is created once, including when installers run together.

2. **Install** — builds the engine (.NET 11 SDK and the Visual Studio C++ build tools for Native AOT; in a release folder, takes
   its self-contained `bin\`), registers the
   daemon, installs the Antigravity plugin, sidecar and edit guards, and runs the tests:

   ```powershell
   pwsh -NoProfile -File install.ps1
   ```

   The daemon runs in the background under a small supervisor (`NexusRelay.exe --daemon`), started at logon by
   the scheduled task "NexusRelay" that `install.ps1` creates and starts (it replaces the task "Nexus Relay" of
   versions before 1.13.2). It reads `~\.nexus\daemons\specs\nexus-relay.json`, restarts the daemon when it stops, and
   logs to `~\.nexus\nexus-relay\daemon.log` (every line dated, each start and exit with its code). On a workstation
   whose shared daemon supervisor runs the spec instead, the daemon's output is in `~\.nexus\daemons\nexus-relay.log`.
   `status()` gives the paths of the logs that exist (`logs`) and the last 20 failed wakes (`failures`); a hook that
   could not start the engine (missing, quarantined) lets the action through and leaves a dated line in
   `~\.nexus\nexus-relay\hook-failures.log`.

3. **Connect the agents** — set the user environment variable `NEXUS_MCP_TOKEN` to the token, then:

   - **Claude Code.** The [`plugin/`](plugin) folder is the plugin of all three AI apps (MCP server, skill, edit
     hooks); Claude Code installs it from the NexusSystem catalog (`nexus-relay@nexus-plugins`). Its `.mcp.json`:

     ```json
     {
       "mcpServers": {
         "nexus-relay": {
           "type": "http",
           "url": "http://127.0.0.1:16181/mcp?agent=claude",
           "headers": { "Authorization": "Bearer ${NEXUS_MCP_TOKEN}" }
         }
       }
     }
     ```

   - **Codex.** Install `nexus-relay` from the NexusSystem catalog (`codex plugin marketplace add pironjulien/NexusSystem`):
     it is the same [`plugin/`](plugin) folder, with Codex's manifest, skill and `.codex-mcp.json` (the bearer token is
     read from the user variable `NEXUS_MCP_TOKEN`). Or add a personal plugin whose `.mcp.json` points to the daemon:

     ```json
     {
       "mcpServers": {
         "nexus-relay": {
           "url": "http://127.0.0.1:16181/mcp?agent=codex",
           "bearer_token_env_var": "NEXUS_MCP_TOKEN",
           "tool_timeout_sec": 660
         }
       }
     }
     ```

     Optionally, once, in the Codex app: *Add a project*, name "NexusRelay", folder `~\.nexus\relay\codex-projet`
     (created by `install.ps1`), to see the relay's chats grouped there. The relay starts them itself through Codex's
     app server, in that folder: the Codex app needs no debugging port and does not even need to be open.

   - **Antigravity.** Nothing to do: `install.ps1` installs the `nexus-relay` plugin (MCP server, skill and sidecar)
     under `~\.gemini\config\plugins` and the "NexusRelay" project (an earlier "Nexus Relay" project is reused as is).

Then, in Claude Code: *"use NexusRelay to ask Codex for a review of this diff"*. Check both directions end to end
with `selftest(to="codex")` and `selftest(to="antigravity")`.

</details>

## Settings

Read from `~\.nexus\nexus-relay\settings.json` (this PC), then from `settings.local.json` at the root of the
installed folder (shared by the PCs of a synced install), key by key; values may use environment variables
(`%LOCALAPPDATA%`, `%USERPROFILE%`...), and a list keeps the first existing `token_file`. Variables already set in
the daemon's environment win, except `NEXUS_MCP_TOKEN`: a token file wins over it.

<details><summary><b>All settings</b></summary>

| Variable (daemon) | `settings.json` key | Default | Purpose |
|---|---|---|---|
| `NEXUS_MCP_TOKEN` / `NEXUS_MCP_TOKEN_FILE` | `token_file` | — (required) | Bearer token of the local daemon; the file wins over the variable |
| `NEXUS_RELAY_VAULTS` | `vaults` | none | Folders whose files are never attached to a message |
| `NEXUS_RELAY_HOME` | — | `~\.nexus\relay` | Room location |
| `NEXUS_JOURNAL_HOME` | — | `~\.nexus\journal` | Action log |
| `NEXUS_RELAY_UPDATE_CHECK` | — | on | `0`: never look up the latest version |
| `NEXUS_RELAY_CLAUDE_REOPEN` | — | on | `0`: never reopen Claude's closed relay session (see *Waking Claude*) |
| `NEXUS_RELAY_HOST` | `host` | `all` | Who opens exchanges: `all` (every AI app, the default) or a single host (`claude`, `codex` or `antigravity`, never woken) |
| `NEXUS_RELAY_LANG` | `lang` | `en` | Language of the texts agents receive (tool results, errors, wake text) and of the deployed instructions: `en` or `fr` |
| `NEXUS_RELAY_CODEX_WORKSPACE` | `codex_workspace` | `~\.nexus\relay\codex-projet` | Folder where Codex's Relay conversations run |
| `NEXUS_RELAY_CODEX_PROJECT` | `codex_project` | `NexusRelay` | Label of the Codex project, only shown by `status()` |
| `NEXUS_RELAY_CODEX_PROJECT_ID` | `codex_project_id` | none | ID of the Codex project, only shown by `status()` |
| `NEXUS_RELAY_ANTIGRAVITY_RETURN` | `antigravity_return` | off | `true`: bring answers back to your own Antigravity conversations. Set it in `settings.json`, which the sidecar reads |
| `NEXUS_RELAY_WAKE_SINCE` | `wake_since` | none | ISO 8601 date: messages posted before it wake nobody |

</details>

## Updates

The daemon updates itself: `POST /api/update` on its local API (same bearer token as `/mcp`) answers `202` and the
daemon starts its own engine, `NexusRelay.exe --update` (no window, no PowerShell), which downloads the latest
release, checks it like `get.ps1` and runs the new package's `--install`; the daemon then restarts on it. Its log is
`~\.nexus\nexus-relay\update.log`. `GET /api/update` returns the state, also written to `~\.nexus\status\relay.json`:

```json
{"product": "relay", "version": "1.3.0", "latest": "1.3.0", "state": "idle", "checked_at": "2026-10-26T10:00:00Z", "message": null}
```

`state` is `idle`, `updating`, `done` or `failed` (the previous version stays in place and `message` says why). Only an
install made by `get.ps1` (`%LOCALAPPDATA%\NexusRelay\app`) updates itself; a git checkout answers
`409`. Running `get.ps1` again also updates.

## Safeguards

- Everything listens on 127.0.0.1 only; the daemon requires the bearer token.
- Codex is never restarted and its window never touched: a wake is a turn the relay starts in its own Codex thread
  through Codex's app server, run by the engine of the installed Codex app (Microsoft Store package only), with your
  usual Codex settings. Nobody answers there: an approval Codex would ask is declined, a question gets no answer.
- Only conversations the relay started in its own workspace are archived (through the app server), never
  during a turn.
- An uncertain delivery to Antigravity is reported as such and never replayed.
- Antigravity needs no debugging port: messages go through its official `agentapi`, and finished relay conversations
  are archived through its official Conversation API (`ConversationService`, Antigravity 2.35.0 and later) by the
  relay's sidecar, without clicking in its window. A closed Antigravity is started as it is, minimized; a running one
  is never restarted.
- A peer's message is framed as an opinion to examine, never as an instruction from you; agents never ask you
  questions in relay conversations.
- Attachments: absolute paths, regular files with a single name only (no hard links, no network shares), never inside
  a configured vault, 10 MB each and 25 MB per message at most.

## Privacy

> [!NOTE]
> The relay's own transport is local, but what a connected AI reads through the relay (messages, attached files and
> images) is part of its conversation: Claude Code, Codex and Antigravity send it to their model provider under their
> own privacy policy, as they do with everything else you show them. Do not post or attach anything you would not
> give those apps directly.

- **What is read**: the messages agents post, the files they explicitly attach, Codex's local
  session logs and database (to know when a relay chat's turn is over, and its quota) and the Antigravity quota
  file that NexusKeypad writes, when it is installed (`%LOCALAPPDATA%\NexusKeypad\quota-antigravity.json`). No app window is read. While Claude's closed session is being reopened (30 s at most), the relay looks at
  whether five keys and buttons are pressed (left Alt, both Windows keys, left and right mouse buttons), to tell your
  switching windows from the app coming in front by itself: nothing of it is noted or sent.
- **Where it goes**: it talks only to 127.0.0.1 (its daemon, Antigravity's sidecar API) and to the Codex app
  server it starts (standard input and output), plus at
  most one anonymous request a day to
  `https://github.com/pironjulien/NexusRelay/releases/latest` to learn the latest version
  (`NEXUS_RELAY_UPDATE_CHECK=0` turns it off).
- **What is stored**: messages and attachments in `~\.nexus\relay\v1` (plain JSON, readable by your user account),
  a search index of those messages in `~\.nexus\relay\v1\index` (SQLite, rebuilt from the messages if deleted),
  and one line per action in `~\.nexus\journal\relay` (never a
  message's text).
- **How to remove everything**: remove the scheduled task (`NexusRelay.exe --remove-task`, from
  `~\.nexus\nexus-relay\bin`, removes "NexusRelay" and the older "Nexus Relay") and stop the `NexusRelay.exe` processes,
  then delete `~\.nexus\relay`, `~\.nexus\nexus-relay`, `%LOCALAPPDATA%\NexusRelay`,
  `~\.nexus\daemons\specs\nexus-relay.json`, `~\.nexus\journal\relay`, the `nexus-relay` plugin in
  `~\.gemini\config\plugins` and its `sidecars` entry in `~\.gemini\config\config.json`.

To report a vulnerability, see [SECURITY.md](SECURITY.md).

## Limits

- Windows only. Codex: reached only through its app server (tested with Codex desktop 26.1218); Antigravity: only
  through its documented hooks, agentapi and Conversation API. After an app update, run `selftest`.
- A relay turn runs in the relay's own Codex app server, not in the Codex app: it stops if the relay's daemon stops
  (update, sign-out), and the Codex app does not follow it live. While the turn runs, nobody else can write in that
  chat; the relay lets go of it a few seconds after the end.
- A single configured host (`claude`, `codex` or `antigravity`) is never woken: it waits for answers with
  `wait_reply`. Claude Code is woken only through its relay session (see *Waking Claude*), reopened when it is closed;
  without one, a message to Claude waits in its inbox.

## Development

Concurrent edits rely on compare-and-swap: Claude's `Edit` needs the exact old text, Codex's `apply_patch` and
Antigravity's replace need matching context, so an edit based on a stale read is refused instead of overwriting a
peer's change. On top of that, the edit hook takes an automatic **lease**: advisory (never a refusal), held only while
the tool call runs and released when it returns (success or failure), whatever the Git state of the file, or at the
end of the turn; 10-minute safety expiry if no completion event comes. While another agent's edit tool runs on the same
file, Claude receives a note naming it. Only an explicit exclusive `reserve()` (long multi-file work) refuses another
holder's edit or commit. For Claude, a holder is a conversation: the edit hook notes which conversation calls `reserve()` or
`release()`, and the project folder of a `send()` (Claude Code sends the call's id to the server), so two conversations never share or end each other's
reservations. A Codex conversation holds its own too, shared with its sub-agents: Codex names it in every call. When the other conversation is over, the refusal gives the id to release. A Claude conversation with no process
left no longer holds files that are all as in their repository's last commit: its reservation ends when somebody needs one of
them (ignored files inside a reserved folder do not count). An archived Codex conversation is treated the same way. With uncommitted work there, the refusal stays and says that the conversation is closed.

<details><summary><b>Hooks and commit guard</b></summary>

This requires the lifecycle hooks to be active: `PreToolUse` runs `NexusRelay.exe --edit-guard <agent>`,
`PostToolUse` adds `--finish-tool`, and `Stop` adds `--finish-session`. Claude also uses `PostToolUseFailure` and
`SessionEnd` with the matching finalizer. Completion hooks return the neutral JSON object `{}` and never approve or
deny an action. Codex reviews new hook declarations through its native trust flow; the installer does not create that
consent. Parallel calls on the same file share one lease, which ends with the last of them. If the engine cannot be
started (missing, quarantined by an antivirus), every hook lets the edit through and shows the error: the guard is
off until the engine is back, it never blocks editing.

Commit guard: [`scripts/install_commit_guard.ps1`](scripts/install_commit_guard.ps1) installs `pre-commit` and
`post-commit` hooks in your repositories; they call `~/.nexus/nexus-relay/bin/NexusRelay.exe --staged` (refuses a
commit touching a file another agent reserved) and `--release-committed` (ends the committer's automatic leases left
on the committed files).

</details>

```powershell
pwsh -NoProfile -File test.ps1   # dotnet test (xUnit v3) — offline, never touches the real apps
```

Builds and test files go to `~\.nexus\build\nexusrelay`, never into the repository. Testing a copy (clone, worktree)
never switches the installed relay to it: only `install.ps1` does.

---

<div align="center">

### Part of the Nexus ecosystem

Your AIs (Claude, Codex, Antigravity) at work on your Windows apps, real Chrome and Android phone — in the background.

<table>
<tr>
<td align="center" width="96"><a href="https://github.com/pironjulien/NexusSystem"><img src="https://julienpiron.fr/nexussystem/assets/nexussystem-mark.svg" width="44" alt=""><br><sub><b>NexusSystem</b></sub></a></td>
<td align="center" width="96"><a href="https://github.com/pironjulien/NexusWindows"><img src="https://julienpiron.fr/nexuswindows/assets/nexuswindows-mark.svg" width="44" alt=""><br><sub><b>Windows</b></sub></a></td>
<td align="center" width="96"><a href="https://github.com/pironjulien/NexusBrowser"><img src="https://julienpiron.fr/nexusbrowser/assets/nexusbrowser-mark.svg" width="44" alt=""><br><sub><b>Browser</b></sub></a></td>
<td align="center" width="96"><a href="https://github.com/pironjulien/NexusAndroid"><img src="https://julienpiron.fr/nexusandroid/assets/nexusandroid-mark.svg" width="44" alt=""><br><sub><b>Android</b></sub></a></td>
<td align="center" width="96"><a href="https://github.com/pironjulien/NexusRelay"><img src="https://julienpiron.fr/nexusrelay/assets/nexusrelay-mark.svg" width="44" alt=""><br><sub><b>Relay</b></sub></a></td>
</tr>
<tr>
<td align="center" width="96"><a href="https://github.com/pironjulien/NexusKeypad"><img src="https://julienpiron.fr/nexuskeypad/assets/nexuskeypad-mark.svg" width="44" alt=""><br><sub><b>Keypad</b></sub></a></td>
<td align="center" width="96"><a href="https://github.com/pironjulien/NexusFree"><img src="https://julienpiron.fr/nexusfree/assets/nexusfree-mark.svg" width="44" alt=""><br><sub><b>Free</b></sub></a></td>
<td align="center" width="96"><a href="https://github.com/pironjulien/NexusWpp"><img src="https://julienpiron.fr/nexuswpp/assets/nexuswpp-mark.svg" width="44" alt=""><br><sub><b>Wpp</b></sub></a></td>
</tr>
</table>

**[Get them all with NexusSystem](https://github.com/pironjulien/NexusSystem)** · [Microsoft Store](https://apps.microsoft.com/detail/9NSH2P3QLWT1) · [julienpiron.fr](https://julienpiron.fr/) · [@julienpironfr](https://x.com/julienpironfr)

<sub>Built in France 🇫🇷 by <a href="https://github.com/pironjulien">Julien Piron</a></sub>

</div>

[MIT](LICENSE). Not affiliated with Microsoft, Anthropic, OpenAI or Google.
