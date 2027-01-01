# Development instructions

## Working with peers

These rules apply to Claude, Codex and Antigravity alike.

- Reach a peer through the relay (`send`/`reply`). Never its CLI (`codex exec`…) or app-server yourself, not even
  in the background, and never a "message to paste" for the user: both put the user's accounts at risk or make the user
  the relay. The relay's own engine is the one exception: it wakes Codex through Codex's official app server (the
  engine of the installed Codex app), in its own threads (16/12/2026, the user's decision: no debugging port on any app).
- Each wake starts from an empty context: state the task (or "review only"), the repository path, the commit SHAs and
  the expected result. A woken peer never asks the user a question (no question box, no sub-agent): the user does not
  read relay chats. If a peer shows the user a question, fix the relay rather than working around it.
- A silent peer is restarted before giving up: `status()` / `track(id)`, then check its process and window; start the
  app if it is closed; if it is frozen (no redraw, input refused), close it cleanly (never kill the whole process tree)
  and start it again, then resend through the relay. Trigger: a first failed wake, or a ring not taken within 5 min.
  If the relay still fails after that, the only fallback is to act in the peer's app in the background (never its CLI or
  app-server, never the user's focus, nothing that puts an account at risk); otherwise hand back, saying what was tried.
- An agreement between agents fixes a plan, never the user's go-ahead. A trial that drives the user's apps (sending,
  picking a model, even a "mini-run") waits for the user's explicit approval and never starts during a pause the user
  decided. Close a debate with "plan only, nothing runs without the user's go-ahead".
- Cross review through the relay only when the user asks for one (or in the cases of the nexus-relay skill), never after
  every change. The independent review RELEASING.md requires for a guardrail change is done by a fresh agent, unless the
  user asks for the peers. Name only the requested recipients, including for reviews. Never trust a report ("100 % done"): read the diff, rerun
  the tests, prove each defect with a test that fails on the old code. Never ask a model to grade the other agents (it
  caused an oscillation loop).
- The three agents may edit each other's own configuration (scripts, hooks, repository instructions) when useful, and
  say so. The common profile and its deployed copies (each agent's global CLAUDE.md, AGENTS.md, GEMINI.md) change only on
  the user's explicit request. Flag a risky behaviour without turning it into a restrictive rule.

## Pitfalls

- Claude is woken through the local per-session inbox of Claude Code (named pipe, `~\.claude\sessions\<pid>.json` and
  peer key). The receiving session must run in Auto mode: in Bypass, Claude Code holds messages from a sender that does
  not declare Bypass, and `crossSessionInbound: accept` is not read from project settings (user, policy or flag only).
  Claude Code answers nothing on the wake's own connection and nothing for an accepted message; it reports a held or
  refused one (`peer_message_status`) to the reply address the wake names, which it reaches only if that pipe's key
  sits in `~\.claude\sessions` under `<pid>.<sha256 of "\\.\pipe\" + lower-cased name>.key` (`ClaudeReceipts`). To test
  it without any account: `claude.exe -p --input-format stream-json` with an empty `CLAUDE_CONFIG_DIR`, a made-up
  `ANTHROPIC_API_KEY` and `ANTHROPIC_BASE_URL=http://127.0.0.1:9`; `--settings {"crossSessionInbound":"refuse"}`
  refuses, `--permission-mode bypassPermissions` holds. A whole turn (tool call, final reply, Stop hook) runs the same
  way against a local stand-in for the Messages API (`ANTHROPIC_BASE_URL=http://127.0.0.1:<port>`, an SSE answer with
  a `tool_use` then one with text) and a Stop hook given by `--settings`: that is how the transcript was read at the
  moment the hook starts (28/11/2026). On 2.1.358 (01/01/2027, 61 turns, under load, with sub-agents) it always ended with the
  `last_assistant_message` of the hook's input: `HostRewake.Settled` checks it at each turn rather than trusting a version.
- Claude's relay session does not need Remote Control: with it off, the app kept its process and four wakes out of four
  were read, one after an hour idle (22/12/2026, 2.1.354; not tried after a restart of the app). In November the app
  stopped the process after its first turn without it: turn it on (`set_remote_control`) only if that comes back.
  `clear_session` stops the process, and with it the inbox.
- A closed relay session is reopened by its link, `claude://claude.ai/epitaxy/<hostSessionId>` (`ClaudeReopen`; measured
  on 22/12/2026, app 19.39161.7: process back in 0.9 s, no message, no Remote Control; the app shows that session
  instead of the current one, hence never while the Claude app is in front). The registry entry goes with the process:
  the id is kept in the state `claude-session` while the session lives. Measured the same day with this code:
  - unlocked, another window in front: the app takes the foreground 0.4 s after the link, the window gets it back 62 ms
    later; 3.4 s in all, watch included (the 2 s wait for a pause in typing was added since);
  - locked (a disconnected remote session is): the app shows the session but its process does not start within 20 s,
    hence never opened there; a lock during the wait counts no failure;
  - a remote session whose own window is minimized: unlocked, `GetForegroundWindow` stays 0 and the process is back in
    0.9 s. So the link is opened with no window in front, once 0 has lasted 1.5 s (it also reads 0 for an instant
    between two windows) and unless the first window on screen is the Claude app or an elevation prompt is up (0 too:
    `consent.exe` runs in the session).

  Not measured: the link with the Claude app closed, which Windows should then start; the Claude app on another virtual
  desktop (its window in front should switch desktops, the return to the user's window should switch back); the daemon's log and the wake
  (`foreground_taken`) say what happened. Never open a real link in a test (`Isolation` sets
  `NEXUS_RELAY_CLAUDE_REOPEN=0`).
  `status()` (`agents.claude.relay_session`) and `selftest` (`claude_session`) say "process ended" when it is closed;
  `remote_control` comes from `bridgeSessionId`, an undocumented field.
- Claude Code 2.1.333 and later end a turn after 8 stop-hook continuations in a row without a tool call
  (`CLAUDE_CODE_STOP_HOOK_BLOCK_CAP`), asyncRewake wakes included whatever their delay. The relay's Stop hook stops one
  wake short of it and leaves the answers unread in the inbox (state `rewake-capped`, shown by `status()`); a tool call
  or the user's next prompt resets the count. Pin the relay session so a
  tidy-up does not archive or delete it.
- The Claude desktop app refuses a CDP port and offers no external way to create a session; a turn woken by a message
  cannot call `start_session` either. A reply to Claude goes back to the requesting conversation (Stop hook), never to
  the relay session.
- `host` defaults to `all` in the engine and the installer as soon as two agents are present; an installer that picked
  the first agent found when `host` was missing reset it three times.
- MCP events (SEP-3415, Claude Code beta, `CLAUDE_CODE_EXPERIMENTAL_MCP_EVENTS`) do not wake Claude for the relay
  (the user's decision, 17/12/2026): Claude Code refuses a subscription in `bypassPermissions` (the user's default, so
  never for replies), pauses events after 20 with no person's message between (the relay session has none), and
  documents them for terminal sessions only. Channels (`claude/channel`) need `--channels` per session, which the
  desktop app cannot pass. What reopens it: events allowed in Bypass and in the desktop app. Then the event first, and
  the current wake (inbox, Stop hook) when the message is still unread a few seconds later.
- Whose reservation it is: Claude Code sends the tool call's id to MCP servers in `_meta` (`claudecode/toolUseId`,
  undocumented, seen on 2.1.354) and gives the same id to the PreToolUse hook with the conversation; `ToolCaller` joins the
  two. `ClaudeFormatTests` runs the whole call with the installed Claude Code and fails if the id goes. A hook's
  `updatedInput` was not used: auto mode can deny a call changed without a permission decision.
- A wake that breaks after an app update: read first what two comparable projects found, `open-cross-session`
  (leeguooooo) and `agmsg` (fujibee); they meet the same undocumented changes of Claude Code's and Codex's channels.
- Project folders (`ProjectFolder.cs`): a message keeps the folder it was sent from (`extra.folder`); `Place` alone decides
  between the project and the general room, and a message once said outside its project (`extra.outside`, event `hors
  projet`) stays there, or two conversations would do it. Never refuse or hold a message for its project.
  A Codex chat without a project works under `~\Documents\Codex`, never taken for a project. Codex: `thread/start` in a folder
  without a decision writes the trust itself, hence `config/read` first (`NEXUS_RELAY_TEST_CODEX_ENGINE=1` checks it on the
  installed engine, empty home, no account). Claude: a hook's input is the same for a typed prompt and for one a local
  program writes to the session's pipe without the `<cross-session-message>` wrapper (seen on 2.1.358): only the
  wrapper tells "relay here" from a peer's text. Tried in the real apps (27/12/2026, `repo` given): Codex's
  project wake, Antigravity's sidecar creating a conversation in another project. Not tried: Claude's project wake, the form
  of Antigravity's `workspace_paths`.
- Who gets an answer (`Asker.cs`, `AnswerReturn.cs`): `extra.asked_by`, the asking conversation's id, copied from the request
  to its replies. Known asker: that conversation or nobody, never a room; unknown: the topic's room. Codex sends
  `sessionId` with each MCP call (a sub-agent's is its root conversation, a fork's its own: measured on 0.180.0-alpha.5.1);
  Claude's comes from the PreToolUse note, so the plugin's matcher covers every relay tool; a sub-agent (Codex: `threadId`
  other than `sessionId`; Claude: `agent_id` in the hook's input) is handed no answer it did not name. Claude Code gives its
  hooks its pid (`CLAUDE_PID`, documented; it and the rest are checked by `ClaudeFormatTests` on 2.1.358): the 12-hour Stop hook
  ends with it, since writing to a closed Claude raises no error. Antigravity's
  `root_conversation_id` arrives from the app and names the conversation that calls (27/12/2026, the user's own one).
  On a user's Codex conversation the relay calls `thread/queue/add`, `update`, `list` and `delete` only, never `thread/resume`,
  `turn/start` nor `thread/queue/start`: Codex does not remove duplicates, hence one claim per attempt, and an uncertain add
  is settled by the list, then by the journal. On a user's Antigravity conversation, `GetConversation` and one `send-message` only:
  no transcript nor database. Off by default (`antigravity_return`), tried once in the real app. Also tried once in
  the real apps (27/12/2026): a Claude session closed while it waits (hook gone in 10 s, answer unread, announced at the next
  prompt), an answer that arrives while a Codex sub-agent works (given to the parent only). Codex launches a sub-agent only when
  the user asks for it, never on a peer's word.
- `test.ps1` runs the engine without Native AOT: a collection expression into a `JsonArray` (`[new JsonObject …]`) passed all
  tests and failed the release build (27/12/2026). Before a release, `install.ps1 -PrepareOnly` builds it and changes nothing.
- The Codex app calls the relay in MCP 2026-07-28, without a session, the relay's own app server in 2025-06-18 with one: never tell
  Codex's conversations apart by `Mcp-Session-Id`. Both send `_meta.threadId` and `_meta.sessionId`, seen on 0.180.0 on 01/01/2027
  without any account (empty `CODEX_HOME`, a `model_providers` entry on a local stand-in for the Responses API,
  `features.mcp_2026_07_28`). A reservation is kept under `sessionId`, which is also the `session_id` of Codex's hooks and the
  `CODEX_SESSION_ID` of its shells.
- Antigravity names a plugin's MCP server `<plugin>_<server>` (its schemas are in `~\.gemini\antigravity\mcp\<name>`), one of the global
  `mcp_config.json` by its name alone: `NativeSidecar.Calls` gives the exact calls.
- Codex's message queue (`thread/queue`) is experimental in its app server: before a release, run `test.ps1` with
  `NEXUS_RELAY_TEST_CODEX_ENGINE=1`, or its two checks on the installed engine are skipped (empty home, no account).
- Compared on 27/12/2026 with what exists (cross-agent, agmsg, agent-bus, Swarm Bridge, Agent Msg Delivery, session-dial, Codex's
  plugin for Claude Code, A2A, ACP): nothing covers the three desktop apps without headless CLIs. What would replace a part:
  MCP events in the Claude app and in Bypass; `codex queue --resume` once it works with the Codex app.
- What only reads Codex's files (database, journals, `config.toml`) is a warning, never a 503 or a refused update
  (`RelayRuntime.Housekeep`, the installer's `RegisterKnownChats`): Codex changes them when it likes.
- Keep the topic and exact repo stable across follow-ups. A unique reverse exchange can return to its original
  conversation. Never infer that conversation from the active window or folder alone. Keep working_folder even
  when the app opens a parent. A user's conversation never goes into a relay-owned topic slot or archive list.
- Antigravity's sidecar lives inside Antigravity: it stops when Antigravity closes (or after a PC restart) and starts
  again with it. `status()` and `selftest` give the reason (`sidecar.reason`, `stopped_at`).
- Delivering peers' messages to Antigravity through its official sidecar and `agentapi` stays (the user's decision,
  13/12/2026): the reference is Antigravity's official FAQ (the unmodified harness driven through its supported
  interfaces), not a forum reply of 15/10/2026 that called it unsupported on a consumer plan. Do not raise it again; a
  change in the official FAQ or terms is what reopens it.
- Signed out of Google, Antigravity still creates a conversation, whose turn ends at once with `plan model not specified`. Its
  Conversation API says nothing of it beforehand (28/12/2026, 2.43.1: it answered as usual meanwhile; only the internal log shows it):
  the sidecar recognizes that error and tries again (`NativeSidecar.SignedOut`). Not tried: sending again to the dead conversation.
- Microsoft Defender (30/11/2026, 1.18.1 and 1.18.2 quarantined as `Trojan:Win32/Bearfoos.A!ml`): the verdict is tied
  to the exact file (one byte changed and the same engine runs), it comes minutes after the first runs (1.18.1 ran
  for 4 minutes, then was quarantined), and an on-demand scan never shows it. Both engines embedded a 23 KB data table
  (Codex interface labels, removed in 1.20.0) as a resource: data of that kind stays a file beside the engine. No
  waiting step before pinning or installing (the user's decision, RELEASING.md section 5): a quarantine is fixed in the
  executable, in a new patch version, never with an exclusion.
- The edit hooks of Codex and Antigravity must never be able to block editing. Codex takes a failed hook command as a
  refusal. Antigravity logs a hook that exits in error and ignores it (fail open; antigravity.google/docs/hooks says
  nothing of it, checked 13/12/2026): its only refusal is `"decision": "deny"` in the hook's JSON output, which is what
  the edit guard writes. Its matchers compare the active tool names verbatim (`edit_file`, `write_file`): retired names
  (`write_to_file`, `replace_file_content`…) match nothing. Both lines still end with `|| echo … >>…\.nexus\nexus-relay\hook-failures.log 2>nul & exit /b 0`
  (`Registration.FailOpen`: a dated trace, then exit 0 in every case; no quote or parenthesis in it). Codex runs its line with
  PowerShell: the whole of it is one string given to `cmd.exe /d /v:on /c "…"`, never a bare `&` or `exit /b` (28/12/2026). Claude's `|| { echo … >>…; true; } 2>/dev/null`
  (`Registration.ClaudeFailOpen`). NexusSystem's `CodexRelayUsesTheNativeEditGuard` and
  `ClaudeRelayHooksUseTheStableEngine` tests pin these lines and change with them.
