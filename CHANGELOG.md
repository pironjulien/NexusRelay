# Changelog

All notable changes to this project are documented in this file.
The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/)
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [1.26.0] - 2027-01-01

### Fixed
- A long `wait_reply` is no longer cut off in Codex after 5 minutes, nor in Antigravity after 3, although up to 10 are promised: both are now
  told to wait 11 minutes for the relay. A delay you set yourself (`tool_timeout_sec`, `timeoutSeconds`) is kept.
- Antigravity, woken by a message, was told to use a server called `nexus-relay`, while the app knows it as `nexus-relay_nexus-relay`: it
  first looked for the tools where there are none. The message now gives the exact calls, under the name this PC uses.
- Each Codex conversation now holds its own reservations, as Claude's do. Another Codex conversation could edit the files one had reserved,
  and end its reservation with a `release()` without an id. A conversation and its sub-agents share theirs.
  An archived conversation that forgot `release()` no longer holds files whose work is all committed.
- A commit refused because another conversation of the same agent reserved the file now says how to end that reservation once the
  conversation is over, as a refused edit does.

### Changed
- At the end of a Claude turn, the background wait for answers no longer reads the conversation file again for up to ten seconds when the file
  already holds the whole turn and no background work is left.

## [1.25.10] - 2027-01-01

### Fixed
- A relay that missed a restart no longer stops the next update: 1.25.9 refused to install over a relay left two versions behind, as the fault
  it fixes leaves them. Any earlier version of the same installation is now asked to restart.
- A relay at work is still found by an update after a second one was started by mistake, or after Windows corrected the PC's clock.
- Antigravity's side of the relay is asked to restart once its new version is in place: asked before, it could come back in the old one.

## [1.25.9] - 2027-01-01

### Fixed
- An update asks a relay started before the PC slept to restart, like any other. It was taken for a leftover of an earlier start of Windows
  and went on in its old version, without a word. An update now says so when the relay at work cannot be identified.

## [1.25.8] - 2027-01-01

### Fixed
- A reservation forgotten by a closed Claude conversation refused the others its files until its duration ran out, up to 24 hours. It now
  ends as soon as somebody needs one of them, when the conversation has no process left and every reserved file is as in the last
  commit; files Git ignores inside a reserved folder do not count. With uncommitted work, a reserved path that Git ignores or that is
  outside Git, or a wildcard path, it still refuses, and says that the conversation is closed and which id to release. Reservations
  made before this update, those of a conversation Claude Code did not list as open at the time, and Codex's and Antigravity's keep
  their duration.
- A follow-up sent to Codex while the relay's own turn was running in its chat goes as soon as that turn ends. It could wait up to
  five more minutes, as it still can after a turn the user runs in the Codex app.

## [1.25.7] - 2027-01-01

### Fixed
- The commit guard refused an AI's own reserved files when the commit went through npm started from Git Bash, which cuts the chain of
  parent processes the guard follows. It then recognizes the AI by the conversation id it inherited. Another conversation's or another
  AI's files are still refused, and so is every reserved file when the ids of two AIs are present.
- A refused commit, or a commit guard that fails, now writes a line in the common journal, as a refused edit already did.

## [1.25.6] - 2026-12-30

### Fixed
- An answer for a Codex conversation the relay had just let go of could get no reply from Codex's engine, and nothing more reached that
  conversation's queue until the engine restarted, up to ten minutes later. The relay now waits until the engine has closed it.
- When a background worker of the relay starts failing, its health report always says since when.

## [1.25.4] - 2026-12-30

### Fixed
- `status()` no longer takes one to three seconds after a quiet half hour: to look for incidents, it opened again every wake and delivery
  file of the last three days. It now opens only those written since its last look.

## [1.25.3] - 2026-12-29

### Fixed
- A request that found Antigravity signed out of Google is tried again at most 15 minutes after the previous try. After a night
  signed out, it could wait more than five hours once Antigravity was signed in again.

## [1.25.2] - 2026-12-29

### Fixed
- A follow-up refused by the Codex conversation it continues, while the topic's relay room is busy or cannot be opened, waits and goes there as
  soon as possible. It was marked uncertain although nothing had been sent, and came minutes late, sometimes never.
- The first message to Antigravity after a pause no longer loses two seconds trying a local address it does not use.
- A Relay conversation kept open in the Codex app no longer keeps Codex's engine running (about 300 MB) just to try to archive it again: once
  the engine is stopped, the next try waits an hour.
- The idle Codex engine is no longer stopped while a message is being handed to it.
- A failed update puts the previous app folder back even when the failure happens while the folder is being switched. Automatic updates could
  stop until a manual reinstallation.
- Without NexusSystem's shared supervisor, a daemon that stops after running well is started again after two seconds; earlier failures no
  longer add up to a minute of pause.
- `wait_reply` follows up to 32 requests at once, and says so. It refused more than three without announcing the limit.
- The answer of a background `wait_reply` is marked read only when the client fetches it, and stays reserved for it until then. If Claude is
  closed or the relay restarts meanwhile, it stays unread and is announced as usual. It was marked read although nobody had received it.
- An answer opened with `read` after a wait that timed out is no longer shown a second time in the same result.
- `cancel` refuses a reply: it made the answer vanish from the inbox of the agent that asked.
- `track` shows the last wake only when it was for the message followed, and an uncertain delivery to Codex no longer says to check in
  Antigravity.
- Updating the relay's address in Codex's `config.toml` keeps every other setting, including those added to the relay's own entry (disabled,
  delays, tool approvals). `[[...]]` tables and sections with a comment on their header could be deleted.
- Vaults set in `settings.json` also protect attachments when the relay runs alone from the `.mcpb` bundle.
- A restart asked by an update is no longer lost when another program holds its request file.
- An attachment with a very long name keeps its extension, so that the recipient can open it as an image or a PDF.
- A short topic such as `nexus` no longer takes in the messages of `nexuswindows` or `nexusbrowser`: only a topic that continues it after a
  hyphen (`nexuswindows-review` for `nexuswindows`) joins it, and a topic that already exists is always kept.
- A cancelled or expired request no longer keeps its topic's Antigravity conversations from being archived.
- Codex wakes no longer stop when another program holds a delivery file for a moment, or when the PC is cut off while one is written.
- A request to Codex whose sending was uncertain when its deadline passed is checked in Codex's journal, then expires and tells its sender. It
  stayed uncertain for good.
- Codex's edit guard answers whichever shell Codex uses. Run by PowerShell, its hooks were all reported as failed and their answer was mixed
  with other text, so that Codex could ignore the refusal of a reserved file. A profile path with a space no longer loses the trace either.
- A request handed to Antigravity while it is signed out of Google is tried again after 20 seconds, then at growing intervals until it is signed
  in or the request expires, and `track` and `status` say so. It was called stopped, and came back five minutes later. Each try that fails
  leaves a conversation that Relay archives. Meanwhile it is no longer called lost after three wakes or an hour: only its expiry ends it.
- A Codex delivery file that cannot be read holds back its own request only, and `status` names the file. It held back every later one.
- An update keeps the engine that an AI app's configuration still names, for example Antigravity's when the update leaves that app out, and
  removes none when such a file cannot be read. Antigravity's sidecar could no longer start.
- A review that cites a file whose name starts with a dot (`.mcp.json:5`) by a partial path is no longer marked as citing a missing file.

### Changed
- The MCP registry entry links to the product's page.

## [1.25.1] - 2026-12-28

### Fixed
- Finished Codex conversations are archived even when the Codex app keeps one of them open. Codex refuses to archive that one, and the
  first refusal ended the tidy-up, every ten seconds: all the others stayed in Codex's list. It is now left aside and tried again every
  five minutes.
- A Codex conversation replaced by another one on its topic is no longer archived while an answer to its own request is still on its way:
  the answer could no longer be delivered to it, and stayed in the inbox.
- A follow-up handed to a Claude conversation is followed until it is read. Refused there, or closed meanwhile, it goes to the relay's room; still
  unread after an hour, its sender is told. It was forgotten at once and could stay unread for twelve hours without a word.
- A follow-up that ends in a relay room no longer counts as an automatic return to the original conversation (eight an hour).

## [1.25.0] - 2026-12-28

### Added
- A follow-up on the same topic and folder can return to the conversation that first asked the peer.
  Codex uses its queue, Claude a live Auto session, and Antigravity an idle conversation when returns are enabled.
  Ambiguous matches stay out of personal conversations.
- Relay can use an approved parent project or the project the sender is working in when the requested folder has
  no project of its own. Read returns the precise working folder even when the app opens elsewhere.

### Fixed
- New Codex rooms show their topic and project or general room in the title.
- When Codex keeps a Relay room open for writing, the next request goes to that room's queue instead of waiting indefinitely for permission to resume it.

## [1.24.5] - 2026-12-28

### Fixed
- An answer owed to one conversation is no longer lost when another one of the same agent uses `progress` or `reply(info=True)` on it:
  both marked it read, and its return was dropped. `progress` now refuses an answer, and a closing note leaves it unread for the
  conversation that asked.
- A request past its deadline is no longer given by `inbox` or `read` during the few seconds before the periodic clean-up: it expires as it
  is looked at, unless its delivery is under way. Once read, it could no longer expire, and an agent could start on obsolete work.
- An expiry cut short by a stop of the relay between two of its writes is finished at the next pass. The request stayed unread for good,
  without a word to its sender.
- `summary` no longer counts an expired request among the open ones, nor, in a review round, one whose final answer was sent with
  `info`: one rule now says what is open, the one `track` follows.

## [1.24.4] - 2026-12-28

### Fixed
- Two spellings of one project (`nexus-test`, `nexustest`) that both received a message in the same second: the last one written to
  is chosen, to the millisecond. It depended on the order of the folders.

## [1.24.3] - 2026-12-27

### Changed
- `send(info=True)` says what it means: nobody is woken and the recipient may never read the message (`track(id)` says whether it did).
  Work or an answer expected goes without `info`: on a real working day, three missions sent as information were never read.

## [1.24.2] - 2026-12-27

### Fixed
- Codex asked something, which itself asks another agent and ends its turn to wait, is no longer declared failed five seconds
  later ("Turn ended without a Relay reply"): the answer starts it again and its own reply still counts. A turn that really
  fails is closed at once as before, and a question left without an answer holds this for 12 hours at most.
- An Antigravity conversation in a state the relay does not know was taken for a busy one, for good and without a word: its
  answer now says why it waits (`track`) and is tried again.
- When a Codex update keeps its chats in a database of another name, the relay found no chat at all and said nothing: `status`
  and health now warn of it. Nothing stops for it.

## [1.24.1] - 2026-12-27

### Changed
- The relay's chats in Codex and Antigravity put themselves away much sooner, each on its own, even while its topic goes on
  (it was 12 hours after the topic's last message, so a busy topic kept them all day):
  - one that only brought answers: archived 10 s after its turn, once they are read;
  - one that was asked something: an hour after its last turn, so that a follow-up finds it with its memory;
  - one that sent a message which may still be answered: 12 hours, since the answer comes back to that very chat.
  Archived, never deleted. A chat you wrote in yourself is kept an hour after its last turn.

## [1.24.0] - 2026-12-27

### Added
- The agent called wakes in the folder of the one who asks (`repo`, else the asking conversation's own folder), with that
  project's instructions, skills and MCP servers: Codex in a folder you approved there, Antigravity in the project that holds
  it, Claude in the session where you once typed `relay here`. When that is not possible the message goes to the
  general room as before, and `project` tells both agents why and the one thing you can do, even when Codex itself refuses to
  open the project (an MCP server it requires does not start) or `repo` is no project. Without a sure folder, nothing
  changes. Tried in the real apps on 27/12/2026, one request each way with `repo` given: Codex and Antigravity worked in
  that project. Claude called in a project (`relay here`) was tested with stand-ins only.
- An answer goes back to the very conversation that asked, whatever the app, or stays unread and visible: never to another
  one. Another conversation of the same agent can look at it (`read`, `wait_reply`) without taking it, and `inbox` only
  gives its id. The conversation that asked also gets it at its next relay call, whatever its age.
  - Codex: in your own conversation, the answer enters Codex's message queue once the turn is over. Codex starts it by
    itself; if you stopped the last turn, after your next one; if the conversation is closed, when you open it. The relay
    never resumes your conversation nor starts a turn there. Tried in the Codex app: the answer
    started a turn in the conversation that asked, and a draft being typed there stayed as it was.
  - Antigravity: its sidecar brings the answer once that conversation is idle, not after a turn you stopped. Tried in the
    Antigravity app. For your own conversations this is **off** by default: `"antigravity_return": true` in `settings.json`
    turns it on.
    Meanwhile their answers stay unread until `wait_reply` or that conversation's next relay call.
  - Claude: tried in the Claude app, the answer woke the conversation that asked. The Stop hook now waits 12 hours instead of 55 minutes (not tried that long), also for what a sub-agent asked,
    and the notice names only the answers of the current conversation. If Claude is closed meanwhile, the hook stops and the
    answer stays unread for its return: the closing was tested with a stand-in, **not with the Claude app**.
  - A Codex or Claude sub-agent is not handed its conversation's answers by just any relay call: it reads (`read`)
    or waits for (`wait_reply`) one by its id. Tested with stand-ins, **not tried in the real apps**. Antigravity does not say when a sub-agent calls.
- Answers to one conversation are grouped (10 minutes at most), with 8 automatic returns an hour; the next ones wait.
  `track` and `status` say where each answer stands, and `send` says when the answer cannot come back by itself.
- `read` gives the start of the request with its answer, and says when the answer is over 12 hours old.

### Fixed
- The relay lets go of a Codex chat a few seconds after its turn, instead of holding it for ten minutes, which kept you from
  writing there ("Conversation open in another application"). A sub-agent still at work is waited for. The release was
  measured on the installed engine; that the message disappears from the Codex app was not checked yet. A message that
  arrives while you write in that chat waits for it, in the general room as in a project, and is no longer shown as a failure.

## [1.23.7] - 2026-12-26

### Fixed
- An answer to Codex or Antigravity no longer expires after 12 hours: it stays unread until it is read.
- `reply` to an answer is refused (`info=True` stays possible): Codex and Antigravity could wake each other endlessly.
  The wake that brings an answer says that it is not to be replied to.
- Codex reading an answer no longer makes the topic forget its Codex chat, and a Codex turn that fails while bringing one
  is tried again, three turns at most, then shown with Codex's reason.
- A Codex turn cut without an end (PC shut down, engine stopped) no longer blocks its topic, whatever its age: after
  twenty minutes of silence, a waiting message opens a new chat.
- An answer that arrives during a `wait_reply` that then ends without it (client closed, call cancelled) wakes its agent.
  Antigravity no longer also gets by a wake the answer its `wait_reply` is about to return.
- An answer still wakes its agent, and is no longer reported as an error to send again, when the note that follows it
  cannot be written.
- `wait_reply` and Claude's Stop hook no longer miss an answer followed by an information note or by a second answer.
  `wait_reply` gives the earlier unread ones in `earlier_replies`.
- A Codex chat that still has a message to receive, or a request of its own without an answer, is no longer archived; it is
  kept for that three days at most.
- When Antigravity refuses a message in a conversation, an answer waits for that conversation, with retries spaced
  out progressively up to five minutes apart, instead of opening a new one that asked nothing. A request still opens a
  new one.
- An Antigravity conversation that only received answers is archived like the others once its topic is over.
- A message is written to the disk before it gets its name: a power cut could leave it empty.

## [1.23.6] - 2026-12-26

### Fixed
- A client that broke its connection before the daemon had accepted it ended the whole daemon, and with it every wait in
  progress. Only that connection is dropped now.
- A file another program holds for a moment (antivirus, backup) is read again for about a quarter of a second before being
  taken for a missing one: a reservation stopped refusing edits meanwhile, and a message was refused as "already exists".
  The list of the relay's Codex chats is no longer written again without what it held, however long the file is held.
- Claude's Stop hook no longer gives up its wait when another program holds its own file, and an answer it brings is marked
  read only once written for the conversation: a failure in the notes that follow no longer keeps it from waking Claude.
- The relay's own supervisor tries an engine that does not start again, waiting longer each time up to a minute: it used
  to end, and the relay stayed stopped until the next sign-in. It also starts the daemon again as soon as it has ended,
  without waiting for a program the daemon had started and that is still running. A log it cannot open or write (full
  disk) no longer stops it.
- An installation or update no longer replaces settings it cannot read: with an invalid `settings.json` or
  `settings.local.json` it stops before changing anything, and settings held by another program when it reads them make it
  fail and put the previous installation back (the vaults and the token's path used to be dropped without a word). An
  invalid `config.json` of Antigravity is left as it is, with a warning, and the result says `kept`, not `plugin`.
- In English, Antigravity's quota and the end of the wake text it receives are no longer in French, and the journal files
  that quota under `quota`.

## [1.23.5] - 2026-12-26

### Fixed
- Reviews go only to the recipients you choose. To ask two agents, name both in `to`.
- Requests with an explicit project folder now show the recipient its root in `read`. A missing or relative
  folder is refused before delivery. The receiving app keeps its own workspace.

## [1.23.4] - 2026-12-25

### Fixed
- A passing error of Codex's database (I/O, busy, locked) is retried three times, about 100 ms apart; if it lasts, the
  message says the database "cannot be read right now" instead of blaming its schema.
- The journal keeps why a call was refused (hard link, network share, secrets vault, invalid argument) instead of
  "attachment refused" or the tool's name, and no longer cuts a French cause at an apostrophe inside a word.
- In English, the outcome of a reply (`done`, `refused`, `failed`), the state `progress` returns, votes, the quality of a
  review, the event kinds of `track`, the reason of an automatic reservation and the running tasks of `status` are no
  longer shown in French; nor is the refusal of the commit guard. Stored data does not change.

## [1.23.3] - 2026-12-23

### Fixed
- An update no longer fails after a restart of the PC ("PID marker predates this process") when the process number of a
  closed Antigravity sidecar, or of an ended daemon, has been given to another program.

## [1.23.2] - 2026-12-23

### Fixed
- `status()` shows the last `selftest` of each agent, Claude included, when every agent may open an exchange (`host`
  `all`, the default): it always said "not tested", and said so in French whatever the language.
- The message a `selftest` sends no longer claims an authorization in someone's name, which a woken agent could find
  suspicious.
- The README and the tool's description say what `selftest` really returns: the Codex link, the Antigravity sidecar and Claude's relay session.

## [1.23.1] - 2026-12-22

### Changed
- Claude's guide says that the relay reopens its closed session by itself, and when the user still has to open it.
- The README lists every setting, and says which host is never woken.
- Tomlyn 2.11.6 reads and writes Codex's configuration.

## [1.23.0] - 2026-12-22

### Added
- A message to Claude reopens its relay session when it is closed (PC restarted, or its process stopped by the Claude
  app), then wakes it; until now it waited for the user. The link used may start the Claude app if it was quit. Never
  while the Claude app is in front, Windows is locked or asking to approve an elevation, a full-screen app or a
  presentation is running, or the user is typing; at most once every five minutes, and no longer after two failures in a row; if the app comes in front of
  another window, that window gets its place back, unless the user went to the Claude app.
  `NEXUS_RELAY_CLAUDE_REOPEN=0` turns it off; `status()` shows `relay_session.reopens`.

### Fixed
- A registry entry left by a Claude session that a power cut ended no longer passes for an open session when Windows has
  given its process number to another program.

## [1.22.3] - 2026-12-22

### Fixed
- `Token refused` (HTTP 401) for Claude or Codex after an installation that replaced an older `NEXUS_MCP_TOKEN`: the
  daemon kept the value of the last sign-in, inherited from its supervisor, over the token file. The file now wins; an
  app opened before the installation still has to be restarted. The Antigravity bridge does not: refused with the
  variable's token, it reads `%USERPROFILE%\.nexus\mcp-token.txt` and tries once more.

## [1.22.2] - 2026-12-22

### Changed
- Claude's relay session no longer asks for Remote Control: the Claude app now keeps its process without it (woken after
  an hour idle). `status()` gives no hint while the session is open, and says to send it a message when it has ended.

## [1.22.1] - 2026-12-22

### Changed
- Claude's guide says the host rule once, and that the relay archives only the conversations it opened itself, never the
  user's other chats in the same project.
- The instructions of the relay's own chats, in English and in French, say once and with its reason that nobody there
  answers a question.

### Fixed
- The provenance checks documented in the README work: they lacked `--signer-repo`, and failed on a genuine release.

## [1.22.0] - 2026-12-22

### Removed
- `file_reservation_paths` and `release_file_reservations`, second names of `reserve` and `release` taken from another
  project (mcp_agent_mail) in 1.5.0: use `reserve(paths, reason)` and `release(id)`.

### Changed
- What a peer wrote is framed as a peer's words everywhere it is shown: a progress note (`track`, `wait_reply`, `summary`)
  and a reservation's reason (`reservations`, `status`, a refusal) came back bare, as if the relay were speaking.
- Every refused tool call is an MCP error (`isError`); only the read tools were. An unknown tool answers -32602.
- Arguments are checked against the tool's schema and the wrong one is named; `"30"` and `"true"` are understood. A
  `due_min` sent as text was dropped without a word. Schemas lose their generated titles (some 6,400 characters less in
  the tool list), and `read` no longer promises to return images: it gives their path.
- `send(to="claude")` says when no relay session is open instead of "wake queued".
- A release package's build provenance is checked even when the GitHub CLI is not signed in, with the bundle published in
  the release, and only the Nexus release workflow's signature is accepted.
- `codex_workspace` is enough on its own; the project label and ID are optional, as is adding the project in the Codex app.
- `CLAUDE_CODE_STOP_HOOK_BLOCK_CAP=0` means no cap, as Claude Code documents it.
- Brackets in a reserved path are ordinary characters (`app\[id]\page.tsx`); `*` and `?` remain the wildcards.

### Fixed
- Messages: a list that names the sender sends nothing (its first message used to go out behind an error); a failure
  after the first recipient names what was already sent; an unwritable room view no longer reports a sent message as
  failed nor deletes its attachments; a message file held for a moment by another program is read at the next pass
  instead of being missed for good; a stuck or talkative git no longer holds `send` and `reply`.
- Wakes: Codex and Claude are woken for as long as a request is valid, across sleep and restarts, instead of one hour. A
  frozen Claude session no longer blocks its worker; a client that connects and leaves no longer ends the receipts of held
  and refused wakes; a Codex turn silent for 20 minutes (two hours while a command or tool runs, sleep not counted) is interrupted; an old uncertain delivery is no longer reported
  again at each start of Antigravity.
- Concurrent processes no longer overwrite each other's journal lines, abandoned waits and given-up requests; a state file
  held by another program is retried for half a second and never leaves a temporary file.
- Two conversations of the same agent using the same request ID no longer refuse or cancel each other: a client that opens
  with `initialize` gets its own session.
- A malformed request is answered (-32700, or 411 for a chunked body) instead of dropped. The stdio bridge carries MCP
  2026-07-28 and passes the daemon's own errors on.
- A failed update says why and can be asked again, without restarting the relay.
- Speed: an edit no longer reads a day of ended leases (set aside in `reservations\ended` for a week, to tell who edited a
  file), and Claude's Stop hook ends at once when no Claude conversation sent anything in the last six hours, and reads the
  transcript once instead of eleven times when none did in the last minute. Working files older than a week are removed.
- Tomlyn 2.11.2.

## [1.21.0] - 2026-12-21

### Added
- The relay finds which of the three AI apps this PC has. One that is not installed is no longer sent reviews by default,
  a message to it is refused at once with the reason, it is never woken, `wait_reply` and the Stop hook stop waiting for
  it, and `status()` says so. Installing it is enough to bring it in (looked up every 30 seconds); an app without a paid
  account is present like any other.

### Changed
- Claude's reservations belong to a conversation. `reserve()` named only the agent, so any Claude conversation could edit
  the files another one had reserved, take its reservation over, and end it with a `release()` without an id. The edit
  hook now also notes which conversation calls a reservation tool: another conversation's edit, `reserve()` or commit is
  refused, with the reservation's id for the case where that conversation is over, and `release()` ends only one's own.
- Without a known conversation (Codex, Antigravity, a conversation opened before this version), `release()` without an id
  is refused when several reservations could be meant, and lists them; two reservations of the same files with different
  reasons stay two.

### Fixed
- A Codex turn that fails (signed out, refused plan or model) closes its request at once with Codex's own reason. It was
  reported as started, repeated twice, then given up on as "Unread after three wakes".
- A Codex database the relay cannot read is a warning in `status()` and `/health`, never a 503: a renamed column could
  have the relay restarted in a loop, cut Antigravity's exchanges and stop the update check. Each housekeeping step now
  runs whatever happens to the others, and neither that database nor Codex's `config.toml` can refuse an update any more.
- Claude's Stop hook stops waiting for a request the relay has given up on, as `wait_reply` already did; it went on for up
  to 55 minutes. An answer that comes after all still reaches the conversation, and a request the peer has opened since is
  still waited for.
- `status()` no longer opens the files of old wakes and deliveries, and reads a topic only for a recent incident. One that
  still takes over a second writes to the relay's log which part was slow.

## [1.20.2] - 2026-12-18

### Fixed
- Stale relay state no longer lingers. A topic's wake backoff tried more than a day ago is dropped at the next wake
  (it had nothing left to delay; `wake-codex.json` still carried a 7-failure hold from October and every topic ever
  woken). Antigravity's launch state now records the launch's outcome (`ready` or `failed`) instead of staying
  `submitted`, and a launch whose outcome is unknown blocks a duplicate only for 10 minutes, so an old `uncertain`
  launch can no longer refuse every later start of a closed Antigravity.

## [1.20.1] - 2026-12-16

### Fixed
- The descriptions of `status` and `selftest`, the server's instructions and the README still spoke of Codex's
  debugging port and interface landmarks: they now name the Codex link (its app server).

## [1.20.0] - 2026-12-16

### Changed
- Codex is woken through its official app server (`codex app-server`, JSON-RPC over standard input and output), run
  hidden by the relay's daemon with the engine of the installed Codex app (Microsoft Store package only), instead of
  being driven through its window and debugging port (9223). A topic's chat is a Codex thread the relay starts in its
  execution workspace (its creation proves the relay owns it) and resumes afterwards; a wake is a turn of that thread,
  with the user's usual Codex settings. The Codex app needs no debugging port, is never restarted, and does not even
  need to be open; the user using it, a draft or an open Settings page no longer holds a wake back. Nobody answers in a
  relay turn: an approval Codex would ask is declined, a question to the user gets no answer.
- Finished relay chats are archived through the app server's `thread/archive`, never by clicking in Codex.
- `status()` shows `agents.codex.link` (the app server's engine, whether it runs, its turns) instead of
  `agents.codex.port`; `selftest` shows `codex_link` instead of interface landmarks.

### Removed
- Every use of a debugging port: Codex is never started with `--remote-debugging-port` any more, the
  `NEXUS_RELAY_CODEX_PORT` variable, `--recover-app codex` (Codex is never restarted) and `--inspect` are gone.
- The interface maps and their tools `where` and `survey`, with `--ui-contracts` and `--card-index`: they existed to
  drive an app's window through its debugging port, which no app is any more. The Codex interface labels
  (`CodexLabels.json`, `scripts/codex-labels.ps1`) are gone with them. Maps already saved in
  `~\.nexus\relay\v1\cartes` are no longer read and can be deleted.

## [1.19.1] - 2026-12-16

### Removed
- The last ways the relay could still reach Antigravity through a debugging port (9227): `--recover-app antigravity`
  restarted it with `--remote-debugging-port`, and `--inspect antigravity` and `survey(app="antigravity")` read its
  window through that port. Antigravity is now only ever started as it is (`--recover-app antigravity` starts a closed
  one, minimized, and never restarts a running one) and reached only through the interfaces it gives its sidecars:
  wakes through `agentapi`, archiving through its Conversation API. `--inspect` and `survey` answer "not used" for it,
  and the `NEXUS_RELAY_AGY_PORT` variable is gone. Codex keeps its debugging port (9223).

## [1.19.0] - 2026-12-15

### Removed
- Support for a local model router in front of Codex (Codex LB, abandoned on 2026-11-24): the `codex_router` and
  `codex_router_start` settings, the `NEXUS_RELAY_CODEX_ROUTER` and `NEXUS_RELAY_CODEX_ROUTER_START` variables, the
  `--router-status` command and `status()`'s `agents.codex.routeur`. A Codex wake no longer waits for a router, and
  Codex's quota comes only from its own session logs.

## [1.18.27] - 2026-12-14

### Security
- The MCP endpoint refuses a request carrying an `Origin` header (403), as the Streamable HTTP transport requires: it
  comes from a web page (DNS rebinding), never from an AI client. NexusBrowser already did.

## [1.18.26] - 2026-12-14

### Fixed
- An update request (`POST /api/update`) reads the latest release from GitHub again instead of trusting a check up to a
  day old: on 14/12 it answered "Already up to date" from a cache naming 1.18.23 while 1.18.25 was out. The daemon's
  daily check also runs again, at most hourly, when its cache names a version older than the running one.

## [1.18.25] - 2026-12-14

### Added
- `wait_reply` runs as a background task (MCP Tasks extension, revision 2026-07-28) for a client that declares it,
  as Claude Code does. The call returns at once, the client polls `tasks/get` and gets the peers' answers as the
  result, and `tasks/cancel` stops the wait. The agent keeps working meanwhile; Claude Code shows the wait in
  `/tasks` and resumes on the answer by itself. A task belongs to the agent that started it. A client that does not
  declare the extension (Codex, Antigravity today) waits as before.

## [1.18.24] - 2026-12-14

### Changed
- MCP 2026-07-28 now follows the final text of the revision instead of its draft. `server/discover` answers
  `supportedVersions`, the server in `_meta`, `ttlMs` and `cacheScope`. Every modern result carries `resultType`.
  On HTTP, the `MCP-Protocol-Version`, `Mcp-Method` and `Mcp-Name` headers must repeat the body (400, `-32020`), an
  unknown version is refused with the supported ones (400, `-32022`), and a method the revision removed, such as
  `ping`, answers 404. Initialize-based clients are unchanged.

## [1.18.23] - 2026-12-14

### Fixed
- `initialize` answers the client's protocol version only when the engine speaks it, otherwise its latest one
  (2025-11-25), as the MCP lifecycle requires. Any version used to be echoed back, even one that does not exist, so a
  client could believe the server spoke it. Clients on 2026-07-28 keep using `server/discover`.

## [1.18.22] - 2026-12-13

### Fixed
- A worker failure is recorded with its start before its message, so /health never shows an error without the time
  it began (a health read between the two, on another thread, made a CI run of 1.18.21 red; 1.18.21 was not promoted).

## [1.18.21] - 2026-12-13

### Fixed
- A Codex wake no longer gives up while Codex rests on its Settings, which replace the app's sidebar (no chat row, no
  project, no sidebar toggle): every wake of a known topic said "Topic chat is not visible" within 50 ms. The wake
  leaves Settings by their own "Back to app" button, and at the end opens them again from Codex's application menu, on
  the Settings page that was open. The labels (settingsBack, openSettings, openSettingsMenu) are read from Codex
  26.1209.5187 in every language it ships, and the built-in French and English table now holds every key.

## [1.18.20] - 2026-12-13

### Fixed
- A Codex wake right after Relay started Codex waits for Codex's sidebar to finish loading its projects and chats
  before saying "Topic chat is not visible": it watches the list until the topic's row or the relay project's
  new-chat button appears, or until the list has stopped changing for 2 s, at most 30 s. A wake 5 s after a restart
  found the list still empty and waited 5 minutes for the next try, past the self-test's limit (Codex answered 23 s
  after it).

## [1.18.19] - 2026-12-13

### Fixed
- The relay gets Codex's debugging port back after Codex updates itself. Codex's updater closes it and Windows restarts
  it with the arguments Codex registers (`--codex-update-attempt=…`), without the port and with no visible window
  (notification area only). The relay asked only visible windows to close, so nothing was asked and every wake waited
  ("Normal close was not confirmed"). With no visible window, no turn running and no unsent draft in Codex's saved
  state, it now asks Codex's hidden windows to close with the same session-end messages Codex's update uses (Codex
  saves each window, then closes), and starts it again with the port. Nothing is ever forced: a refusal, a running turn,
  a draft or an unreadable state leaves Codex as it is, with that reason.

## [1.18.18] - 2026-12-13

### Fixed
- A Codex wake for a new topic makes no gesture (mode, project) while Julien's unsent new-chat draft is hidden from the
  current view (Codex left on its Settings, or showing another chat): before any gesture it reads Codex's saved state
  (`.codex-global-state.json`, read only) and waits while that draft holds Julien's text, or while its absence cannot
  be shown (file missing or unreadable, unknown shape), with that reason. Drafts of existing chats, an empty draft and
  Relay's own leftover wake text never hold a wake.

## [1.18.17] - 2026-12-13

### Fixed
- Codex's interface map no longer reports its new-chat button and mode switch as gone on Codex 26.1209. The survey read
  its label index from `app.asar` only, where 26.1209 keeps just its native menus (275 labels instead of the whole
  interface, now in `webview.asar` as one gzip table per language): every other label was masked, and the mode switch
  could not be recognised. It also began while Codex showed its Settings, whose sidebar replaces the app's: landmarks
  that live in the app's sidebar are now "unverifiable" there, never "gone". A map made by the earlier survey for the
  installed Codex is surveyed again once.
- A Codex wake for a new topic waits, before any gesture, while Julien has typed an unsent draft in a new chat: Codex
  26.1209 keeps one new-chat draft for every project, so the wake would have carried it into the relay's project and
  switched modes and projects around it. Resuming a known topic, and drafts kept in existing chats, never hold a wake
  (thanks to Doplars, #16).
- Restoring Julien's project by its name opens a project only when its new-chat button is unique (or Codex shows the
  same project twice): two projects with that name open neither (#16).

## [1.18.16] - 2026-12-13

### Fixed
- A Codex wake that meets the user in Codex is deferred and says so: it was reported as a failure, "Configured Codex
  project Nexus Relay missing", although the project was there (seen in a real self-test on Codex 26.1209).

## [1.18.15] - 2026-12-13

### Fixed
- No more false "degraded" health (HTTP 503) after the PC wakes from sleep: the relay measured its workers' ages on the
  wall clock, so the first check after a night's sleep found them 80,366 s old although they had just resumed. Ages now
  count only the time the PC was awake, the relay's log says "resumed after sleep", and its health lines name the
  engine version.
- Antigravity's edit guard matches only the edit tools Antigravity still has (`edit_file`, `write_file`); the retired
  names it listed (`write_to_file`, `replace_file_content`, `multi_replace_file_content`) matched nothing.
- When Antigravity's sidecar is not running, `status()` and `selftest` say why: Antigravity is closed (the sidecar runs
  only inside it and starts again with it), the sidecar was stopped for a new engine, or it ended without a word. The
  sidecar records why it stops.
- A long exchange between agents no longer loses answers to Claude Code's limit of 8 Stop-hook wakes in a row
  (Claude Code 2.1.333, `CLAUDE_CODE_STOP_HOOK_BLOCK_CAP`): one wake short of it, the answers stay unread in Claude's
  inbox instead of being marked read and dropped, `status()` shows `rewake_capped`, and the user's next prompt lists
  them. A tool call or a prompt in the conversation resets the count.
- An interrupted Claude turn releases the conversation's edit leases at once (Claude Code 2.1.335 `Interrupt` hook)
  instead of waiting for their expiry. Older Claude Code versions ignore this hook.
- `status()` and `selftest` say when Claude's relay session exists but its process has ended, or when Remote Control
  looks off for it (Claude Code 2.1.340 turns Remote Control off when the PC signs in to another Claude account).
- Codex 26.1209: after a wake, a chat without a project is restored through the project menu's "Don't work in a
  project" item (the clear-project button is gone), and a collapsed sidebar shown as a preview is opened through its
  "Pin sidebar" button. A restore that fails is named in the wake result (`project_restore_error`) instead of a silent
  wait. The interface labels were read again from Codex 26.1209's files.
- The README no longer says the relay was tested with a Codex version whose labels were only read from its files, and
  says that the way the relay reaches a Claude session's inbox is not documented by Claude Code; a test runs the
  installed Claude Code in an empty profile and fails when those files change.

## [1.18.14] - 2026-12-13

### Fixed
- Codex is woken for a new topic whatever the language of its interface (#14): the project's "new chat" button is
  found by the project row Codex itself renders (its project ID and the button's own label), no longer by its text
  in a table of translations. A language, or a variant of one, missing from the table no longer leaves the wake
  waiting. The translated labels remain the fallback.
- A topic's existing Codex chat is resumed while the sidebar is collapsed: the sidebar is opened, the chat selected,
  then the sidebar closed again. Until now every wake of such a topic was deferred.
- With an explicit Codex project, a collapsed sidebar no longer hides the project: it is opened before Home is
  reached and the project checked.
- After a wake, the chat you had open is reopened first; your project is reselected through a new chat only when there
  was no chat to reopen.
- `scripts/codex-labels.ps1` reads Codex 26.1209, which moved its interface to `webview.asar`.

## [1.18.13] - 2026-12-10

### Security
- Built with .NET 11.0.1, Microsoft's security update of 2026-12-08: NexusRelay.exe, compiled ahead of time with Native AOT, embeds the fixed runtime.
  Nothing changes in how you use it; the update arrives like any other version.

## [1.18.12] - 2026-12-04

### Fixed
- The Codex chat reader checks the whole schema of Codex's database before its query: the `threads` columns it needs,
  the `thread_spawn_edges` table, `threads.source`, SQLite's JSON functions and the started-chat columns. A missing
  optional part no longer fails the read; a missing required column is named. Every SQLite failure carries SQLite's own
  code and message. On 02/12 the automatic tidy-up of Codex chats failed with "Codex app database schema is unreadable"
  and no cause.
- The tidy-up of Codex chats archives nothing when Codex's database schema differs from the expected one, and writes
  the precise cause once to the relay's log (again only when it changes).
- When `/health` turns 503, or its cause changes, the relay writes the health body to its log (`nexus-relay.log` under
  the workstation's supervisor): which worker is missing, stuck or failing, its error and since when (`since`), and the
  running activities; one line when it is back to 200. On 30/11 and 01/12 the relay was restarted as frozen after 503
  answers whose cause nobody had kept.

## [1.18.11] - 2026-12-01

### Fixed
- The edit guard writes the common journal (action `edit_guard`): a refused edit (`refus`, the holder, never the file
  or the reason), a lease that could not be written, and a failed hook (the exception's type only). Before, even a
  refusal left no line. A failed `--await-replies` or `--notice` hook is journaled too (`await_replies`, `notice`):
  their error went only to a stderr nobody reads.
- A hook line that cannot start the engine (missing, quarantined) still lets the action through and now leaves a dated
  line in `~\.nexus\nexus-relay\hook-failures.log` (the Codex, Antigravity and Claude hook lines). On 30/11 the
  quarantined engine left no trace at all.
- A wake that throws leaves what a failed wake leaves (its `réveil` event, its journal line, `last_wake`, the per-topic
  backoff) before the worker reports it. It left none of them, and was retried every 2 seconds.
- The daemon log of the relay's own supervisor dates every line and records each start and exit with its exit code.

### Added
- `status()` keeps the last 20 failed wakes and worker errors (`failures`, newest first, a repeat counted on the
  newest): `last_wake` is overwritten by the next wake and `bell.errors` cleared by the next success.
- `status()` gives the paths of the logs that exist on the PC (`logs`): the daemon's output (under the workstation's
  supervisor `~\.nexus\daemons\nexus-relay.log`, not the `~\.nexus\nexus-relay\daemon.log` the README named alone),
  the supervisor's and the last update's logs, the journal folder, and the last hook lines that could not start the
  engine. The README and the skills say so.

## [1.18.10] - 2026-12-01

### Fixed
- `wait_reply` on the id of one's own reply is refused at once, with the reason: a reply never gets an answer.
  Codex waited 5 minutes that way during the three-agent test of 2026-12-01.
- The journal names a busy peer ("Topic chat is still working") `pair occupé` instead of `chat introuvable`.

## [1.18.9] - 2026-12-01

### Removed
- The map of Antigravity's interface is no longer surveyed every 30 minutes, nor shown by `status` and `selftest`:
  since 1.18.8 the relay reaches Antigravity only through its official sidecar APIs. Codex's map is kept.

## [1.18.8] - 2026-12-01

### Changed
- Antigravity no longer needs its debugging port (9227). Google's terms (section 6, updated late November 2026) allow
  the unmodified Antigravity "through its supported interfaces": deliveries already went through its `agentapi`, and
  finished relay conversations are now archived by the relay's sidecar through Antigravity's official Conversation
  API (`product.v1.ConversationService`, Antigravity 2.35.0), instead of clicks in its window. The relay no longer
  restarts a running Antigravity to open the port; a closed one is started as it is, minimized. `status` reports
  `running` and the last tidy instead of the port, and `selftest` no longer reads Antigravity's interface.

### Fixed
- Codex journals compressed by Codex (`rollout-….jsonl.zst`) are read (.NET's own Zstandard). A compressed chat was
  taken for one without a journal, which kept Codex "unknown" and blocked its restart with the debugging port.

## [1.18.7] - 2026-12-01

### Fixed
- Codex's activity is read again for every chat that ran a turn. 1.18.6 took `has_user_event` as the sign that a chat
  was used, but the Codex app leaves it at 0 even for chats that ran turns, so Codex always looked idle and could be
  restarted while working. A chat now counts as used once it has a first message or used tokens.
- A topic's next message reaches Codex again. The new chat of a wake was looked up before Codex wrote its row, was never
  remembered as the relay's, and every later message of the topic was refused ("Stored topic chat has no verified
  ownership"). The relay now waits for the row, and a chat it failed to remember is registered from its journal's proof
  (the relay wake naming one of the mailbox's messages).

## [1.18.6] - 2026-12-01

### Fixed
- A blank Codex chat (opened, never sent a message, journal gone) no longer makes Codex's activity "unknown". One left
  open since 06/11 kept the relay from ever restarting Codex with its debugging port, so every wake of Codex was
  deferred once Codex was opened without the port.

### Removed
- CI: the zizmor workflow audit. CodeQL (language `actions`) and OpenSSF Scorecard already audit the workflows.

## [1.18.5] - 2026-12-01

### Fixed
- A failed installation no longer claims "the previous installation was put back" when no working engine is left.
  When an antivirus had already removed `~\.nexus\nexus-relay\bin\NexusRelay.exe` and the next update failed, the
  installer said so over a folder without any engine. It now checks that engine after putting things back and, when
  it is missing or does not start, says that the relay is stopped and the edit guards let every edit through until
  an installation succeeds.
- The README named Codex desktop 26.1021 and Antigravity 2.26 as the tested versions; it now names 26.1120 and 2.36,
  and a test keeps the Codex version equal to the one the interface labels were read from.

## [1.18.4] - 2026-12-01

### Fixed
- A missing engine no longer stops Codex and Antigravity from editing files. Their edit hooks call
  `~\.nexus\nexus-relay\bin\NexusRelay.exe`; when an antivirus quarantined that file (1.18.1 and 1.18.2), both apps
  took the failed hook as a refusal and refused every file edit on the PC until the engine was back. Their hook
  commands now end with `|| exit /b 0`: an engine that cannot be started lets the edit through and its error is
  shown, as Claude's hook and the commit guard already did. An engine that runs still refuses a file another agent
  reserved. Codex asks once to review the changed hooks.
- Codex is woken whatever the language of its interface again
  ([#14](https://github.com/pironjulien/NexusRelay/issues/14)), in a form Microsoft Defender accepts. The Codex
  buttons the relay uses (new chat in the relay's project, project selector, sidebar, archive, mode) are known in
  the 65 languages Codex ships, and the project named by the selector is read whatever the punctuation of the
  language. The table of these texts is now the file `CodexLabels.json` beside `NexusRelay.exe`, no longer a
  resource inside it: the engines of 1.18.1 and 1.18.2, which embedded it, were quarantined. Without that file the
  French and English texts still work. `scripts/codex-labels.ps1` rebuilds the table from the installed Codex app.

## [1.18.3] - 2026-11-30

### Fixed
- The engine installs again where Microsoft Defender protects the PC. Defender blocked the `NexusRelay.exe` of 1.18.1
  and 1.18.2 (`Trojan:Win32/Bearfoos.A!ml`, a false positive of its machine-learning detection) and put it in
  quarantine: the update failed, the relay stopped, and the edit guards of Antigravity and Codex, which call that
  file, refused every edit. 1.18.3 is the 1.18.0 engine again. If one of these two versions was installed on your PC,
  install 1.18.3.

### Removed
- The Codex interface labels in every language (1.18.1) are withdrawn with it: waking Codex needs its interface in
  French or English again ([#14](https://github.com/pironjulien/NexusRelay/issues/14) is open again), until that
  change comes back in a build Defender accepts.

## [1.18.2] - 2026-11-30

### Fixed
- The engine is installed again where Microsoft Defender protects the PC. Defender's machine-learning detection
  flagged the `NexusRelay.exe` of the 1.18.1 release (`Trojan:Win32/Bearfoos.A!ml`, a false positive on that one
  build: the same source compiled again is not flagged) and quarantined it, so an update to 1.18.1 failed and left
  the relay stopped. 1.18.2 is the same code, built again. If 1.18.1 was quarantined on your PC, install 1.18.2.

## [1.18.1] - 2026-11-30

### Fixed
- Codex is now woken whatever the language of its interface
  ([#14](https://github.com/pironjulien/NexusRelay/issues/14)). The relay recognized the Codex buttons it uses (new
  chat in the relay's project, project selector, sidebar, archive, mode) by their French and English texts only: with
  Codex in Simplified Chinese, or any other language, a message for a topic with no Codex chat yet was never
  delivered and the request timed out, although the project was visible. These texts are now known in the 65
  languages Codex ships (64 read from the app itself, English from its code; `hi-Latn` keeps the English texts), and
  the project named by the selector is read whatever the punctuation of the language (full-width colon, quotation
  marks, no-break space). `scripts/codex-labels.ps1` rebuilds the table from the installed Codex app.

## [1.18.0] - 2026-11-28

### Added
- An answer now says which of your other messages the peer never read. When Claude, Codex or Antigravity answers a
  request with `reply`, the relay looks at the other messages the requester sent it in the same topic (follow-ups,
  notes sent "for information", earlier requests) and attaches the ids of those it never opened: the answer carries
  `not_read`, shown by `wait_reply`, `read`, `inbox` and by the Stop hook that brings an answer back to a Claude
  conversation. Until now the requester had to call `track` on each message to find out that an answer had been
  written without a follow-up. The list is short (the 8 newest), absent when everything was read, and starts again
  from nothing when the topic is closed; a cancelled or expired message is not listed (`track` already says so).

## [1.17.0] - 2026-11-28

### Added
- The relay now knows when Claude holds or refuses a wake, and says so. Until now a wake written to Claude's relay
  session was reported as "woken" whatever the session did with it, while Claude Code holds a message for your
  approval when the session runs in *Bypass permissions*, and drops it when a setting refuses messages from other
  sessions. The wake now carries a reply address, and Claude Code answers there when it holds or refuses the message:
  `track`, `wait_reply` and `status` then say "held by the Claude relay session" or "refused by the Claude relay
  session" instead of "woken", and `wait_reply` returns at once with that reason instead of waiting for its timeout.
  A held wake is never sent again (each new one would show you one more held message); it becomes "woken" when you
  let it through, and an incident if it is denied or expires. A refused wake is retried later like any failed wake.
  Nothing changes for a wake Claude accepts: Claude Code answers nothing then, and `read` still confirms the pickup.
  Checked against Claude Code 2.1.330 on test sessions without any account: refused and held are both known within
  20 ms. The reply address is a local named pipe with its key next to Claude Code's session registry, removed when the
  relay stops; nothing leaves the PC.

### Changed
- CI actions updated (CodeQL 4.39.4, Scorecard 2.6.0).

## [1.16.0] - 2026-11-27

### Changed
- Runs on .NET 11. The engine is still one `NexusRelay.exe` compiled ahead of time with Native AOT, so there is
  nothing to install or update on your side: the next update brings it like any other version.

## [1.15.4] - 2026-11-27

### Fixed
- Codex closed while relay chats wait to be archived no longer fills the log with errors. The tidy-up threw
  "Codex debug port unavailable" and wrote a full stack trace every 14 seconds (38 times on 24/11, 427 since 06/11);
  it now waits for Codex's port quietly, as it already did for Antigravity. A test checks it.
- A closed Antigravity no longer counts as "running without its port". The counter kept running while Antigravity was
  closed (since 26/11 12:04), so the next time you opened Antigravity without its debugging port the relay would have
  closed that window at once to restart it. The counter now restarts from zero whenever Antigravity is closed, and a
  restart attempt, even a postponed one, is made at most once an hour instead of every minute. A test checks it.
- Reading Codex's labels from a large minified language file no longer times out. The pattern retried each character
  of a quoted value; it now reads each value in one pass (16 MB in well under a second), and a scan that still runs
  out of time is postponed instead of failing the tidy-up worker, which had made `/health` answer 503 on 24/11. Tests
  check both.
- The map-survey tests no longer fail on a busy PC after their checks have passed: they killed Chrome's whole process
  tree from outside, and a Chrome child already exiting at that moment refused it ("Access denied"). Chrome is now
  asked to close itself and the test waits for it; the forced stop remains only for a browser that does not close.

### Changed
- Test dependencies: xunit.v3 4.0.3 (Microsoft.Testing.Platform 2.5.2, xunit.analyzers 2.3.0).

## [1.15.3] - 2026-11-24

### Fixed
- An app the relay starts no longer stays in front of you. When Codex or Antigravity was closed, the relay started it
  and minimized its window without activating it, but gave up that step as soon as you typed or moved the mouse
  elsewhere: Codex, started for a selftest, then stayed maximized in front of you, and every later wake was postponed
  as "Julien is using Codex". The windows of a launch are now always minimized without activation, and the
  foreground goes back to your previous window when the launch took it; only the emergency stop leaves them alone.
  A test checks it.

### Changed
- Dependencies: Tomlyn 2.11.1; CI actions updated (CodeQL 4.39.3, setup-dotnet 6.1.0, NexusSystem workflows 1.8.0,
  zizmor 0.8.1). Dependabot no longer proposes a new major of the AOT compiler or trimmer alone: they follow the SDK
  that `global.json` pins.

## [1.15.2] - 2026-11-14

### Fixed
- A stale request is no longer delivered late: a request past its due time (`due_min`), or not delivered within
  12 hours (the delay after which an idle topic is archived), now expires instead of waking its recipient. Neither
  the relay's wakes nor Antigravity's sidecar deliver it any more; it is marked `expired` with its reason, shown by
  `track`, `status` (incidents) and the topic summary, `wait_reply` returns `expired`, Claude's Stop hook reports it
  closed, and a recipient that opens it anyway is told it is obsolete (`reply` is refused). Before, a request due on
  11/11 stayed queued while Antigravity's sidecar was down and was handed over three days later in a new
  conversation, where Antigravity worked on an obsolete question.
- Antigravity conversations abandoned long ago no longer count as an agent at work: a last step that is itself over
  (`DONE`, `ERROR`, not a response asking for tools) with nothing after it for 30 minutes means the turn was given up.
  Three conversations stopped on 29/10 by a failed hook or a system message, never archived, kept "an agent is working"
  true for good, so every wake of an Antigravity without its sidecar was postponed (17 times for the request above)
  instead of restarting it. A step still running, or a response waiting for its tools, keeps the turn busy whatever
  its age.

## [1.15.1] - 2026-11-08

### Fixed
- An uncertain Codex wake is now settled by Codex's own journal instead of staying stuck: when the user came back to
  Codex during the send check, the wake text stayed in the topic chat's draft, the request was never delivered, never
  replayed, and every later wake of the topic waited behind that draft. Two minutes after Enter, a wake found as a user
  turn in Codex's journal counts as delivered (never sent twice); one absent from every journal counts as not delivered
  and the bounded retry may wake again.
- A draft that is exactly Relay's own wake text is recognized as Relay's leftover and cleared in the verified topic
  chat before the new wake; any other draft is still the user's and is never touched.

## [1.15.0] - 2026-11-08

### Changed
- The engine is compiled ahead of time with Native AOT: the release packages and the `.mcpb` bundles carry one
  `NexusRelay.exe` per architecture (win-x64, win-arm64), with no .NET runtime and no JIT. Measured on the same PC
  against 1.14.1, with the same method (isolated `--http --protocol-fixture` daemon, then the real `--http 16181`
  daemon after 5 minutes):
  - engine on disk: 1 file of 11.4 MB instead of 195 files and 77.9 MB;
  - start-up until the first `tools/list` answer: 37 ms instead of 93 ms (median of 15); `--version` 11 ms instead of
    46 ms;
  - isolated daemon at rest after 5 minutes: working set 26.4 MB instead of 36.8 MB (private bytes 17.6 MB instead
    of 11.1 MB: the AOT garbage collector reserves its heap up front);
  - real daemon (Claude, Codex and Antigravity connected) after 5 minutes: working set 72.9 MB instead of 134.6 MB,
    private bytes 74.7 MB instead of 95.7 MB, although two end-to-end wake self-tests ran during the AOT window.
- Windows interop without the runtime binder or the built-in COM wrappers: the desktop launch broker (Explorer's
  `ShellWindows` and `Shell.Application`) goes through a source-generated `IDispatch`, the Task Scheduler and the
  Store app activation through `[GeneratedComInterface]` interfaces, window enumeration through an
  `UnmanagedCallersOnly` callback and the process snapshot through a blittable `PROCESSENTRY32W`; JSON strings are
  written with a source-generated context. The trimming and AOT analyzers run in every build, warnings as errors.
- The AOT compiler and trimmer packages are pinned in `packages.lock.json`; building from a clone (`install.ps1`) needs
  the Visual Studio C++ build tools.

## [1.14.1] - 2026-11-08

### Fixed
- The common journal of the Nexus tools is written again (`%USERPROFILE%\.nexus\journal\relay\<agent>\<YYYY-MM>.jsonl`,
  format v1): the move to the native engine (30/10) had dropped it with the Python engine, so NexusSystem and `NexusJournal revue`
  saw no relay activity since 30/10. One line per `send`, `read`, `reply`, `wait_reply`, `cancel`, `close`, wake
  (`wake`, `✗` with its short cause for a failed one), Antigravity delivery (`livraison`) and peer turn stopped on an
  error (`tour`); `outil` is the engine version, `ms` the duration, `erreur` a short cause, never the text of a message.
  A test checks that each action writes its line in the common format.

## [1.14.0] - 2026-11-08

### Changed
- Installation and updates are in the engine: `NexusRelay.exe --install` (C#) does every step the PowerShell
  installer did, with the same result on the PC: app folder, immutable engine copy in `versions`, stable copy `bin`
  checked before and after its switch, settings, shared token, host, daemon spec, cooperative restart requests of the
  daemon and the sidecar (ownership checked through the Windows TCP table and the process image), scheduled task
  "NexusRelay" through the Task Scheduler API, Antigravity plugin, sidecar and project, edit hooks, user variable
  `NEXUS_MCP_TOKEN` and the clients declared. Its messages are in English, and in French when Windows is displayed in
  French.
- `get.ps1` is a minimal starter: it downloads the release package, checks it against `SHA256SUMS.txt` and, when the
  GitHub CLI is signed in, its build provenance, then starts the package's own engine. `install.ps1` only builds the
  engine of a clone (and runs `test.ps1` before anything is installed), or starts the engine of an unpacked release
  (what the `get.ps1` of an earlier version runs).
- The daemon's update (`POST /api/update`) starts the engine itself (`NexusRelay.exe --update`: download, checks, the
  new package's `--install`), no longer Windows PowerShell with `-ExecutionPolicy Bypass` on a script.
- A failed installation or update puts the previous one back: app folder, stable copy, spec, settings, engine
  pointer, Antigravity plugin, sidecar and configuration, scheduled task; the daemon and the sidecar are asked to
  restart on the restored engine. Old engine folders are removed only once the run has succeeded, and never while an
  engine runs from them.
- Uninstalling the task: `NexusRelay.exe --remove-task` (was `scripts\RelayTask.ps1 -Remove`).
- Restarting the Codex app finds its package natively (the user's package folder, confirmed by the Windows package
  API) instead of starting a hidden PowerShell child.
- The commit guard installer (`scripts/install_commit_guard.ps1`) speaks English, and French when Windows is
  displayed in French; it was French only. The `lang` setting still chooses the language of the instructions deployed
  for the agents, which now includes the description of the Antigravity sidecar.

### Removed
- `scripts\update-native.ps1`, `RelayTask.ps1`, `Restart-Relay.ps1`, `Remove-RelayVersions.ps1`,
  `Resolve-NexusToken.ps1`, `Resolve-RelayPath.ps1` and `Configure-AntigravityRelay.ps1`, and their test fixtures:
  their logic is in the engine, covered by xUnit tests (fresh install, update while an engine runs, failure then
  restore at each step, scheduled task migration, restart ownership, token, cleanup of old versions).
- `NEXUS_RELAY_DOWNLOAD_ONLY`, a test variable of `get.ps1` that nothing used.
- `native/QUALIFICATION.md`, the October qualification report of the switch from Python, which no longer described
  the product (the Git history keeps it).
- The daemon supervisor no longer reads the retired `python` key of its spec: every native install writes `exe`.

### Fixed
- The installer no longer runs a stable engine that is not a Windows program image (a corrupted or truncated file):
  it is treated as unhealthy and replaced without being started, so Windows never shows its "16-bit application not
  supported" box, which blocked the update until clicked.
- Tests: no test can show a Windows error box. The test process sets the error mode (no critical-error, crash or
  missing-file box) when it loads, and every process it starts inherits it; a test checks it in a child process.
- Tests: the user-application lifetime test is deterministic under load and when two test runs overlap (another
  session's test gate). Its fixture was published to, and kept its state files in, one shared folder
  (`~\.nexus\build\nexusrelay\lifetime`, with a shared `obj`), so concurrent runs deleted and overwrote each other's
  files; it is now built and run in the test's own folder. It read the child's heartbeat without sharing the file with
  its writer, and judged survival after a fixed 1.6 s sleep: the beat is now read shared, and survival is a beat
  written after the caller's job was closed, each wait bounded by a 60 s deadline instead of a fixed time.

## [1.13.11] - 2026-11-07

### Fixed
- An update no longer fails while a Claude conversation waits for relay answers. 1.13.10 copied `engine.lock` into
  the stable folder `~\.nexus\nexus-relay\bin`; the `Stop` hook (`--await-replies`, up to 55 minutes) ran from that
  folder and held it, so the next update could not rename `bin` aside and stopped before the engine pointer, the task
  and the clients. The lock now protects only the versioned copies (`%LOCALAPPDATA%\NexusRelay\versions`): it is no
  longer copied into `bin`, and an engine started from `bin` never holds one. The waiting hook now runs the versioned
  copy named in `engine.txt`, as the Antigravity bridge does, so no long-running process uses `bin`. A process still
  running from `bin` (a hook of an earlier version) no longer blocks an update: Windows refuses to rename a folder
  with mapped files, so its content is moved aside file by file and the new files take their place; the old lock is
  removed once released.
- Tests: an update succeeds while a 1.13.10-like waiter runs from `bin` and holds its lock; the lock check of the
  cleanup is tested where Windows would accept the rename (lock held through a hard link); the unreadable-engine case
  uses a real running engine its owner cannot query (empty DACL); an engine run from `bin` holds nothing there; the
  `Stop` hook command runs the versioned copy through Git's bash.

## [1.13.10] - 2026-11-07

### Fixed
- The cleanup of old engine folders no longer relies on Windows refusing to rename the folder of a running program:
  Windows does rename it when the program keeps no file open in it (a single-file engine is only mapped).
  Each engine now holds the `engine.lock` the installer writes in its version folder for its whole life (path
  independent: junction, MSIX redirection, elevated view); a running `NexusRelay.exe` is located by
  `QueryFullProcessImageNameW`, which also reads an elevated process; when one cannot be read at all, no folder is
  removed. The rename aside stays as an extra check. The same rules now protect the `bin.old-*` copies of the stable
  folder, which were deleted outright. Tests: a held lock keeps a folder Windows would rename, an unreadable engine
  keeps everything, a running engine holds its lock and is found by its image path.

## [1.13.9] - 2026-11-07

### Fixed
- An update no longer deletes the files of an engine version a running process still uses. The installer removed old
  versions (`%LOCALAPPDATA%\NexusRelay\versions\<fingerprint>`) unless the process list named a running
  `NexusRelay.exe` inside them; an engine whose path it could not match (elevated, MSIX-redirected or reached through
  another spelling of the path) lost every DLL it had not loaded yet and answered each call with an empty error, as
  NexusFree did before 1.3.3. Now the file system decides: an old version is first renamed aside, which Windows refuses while
  an engine holds files in it, and only a folder renamed aside is deleted; one in use stays whole until a later
  install (`scripts/Remove-RelayVersions.ps1`, with a test that runs an engine from an old version during the cleanup).
- Installing or updating no longer leaves the retired `scripts/bridge.ps1` in Antigravity's `nexus-relay` plugin
  folder: the installer only adds files, so the 1.13.8 update kept the old PowerShell bridge next to `start.cmd`.

## [1.13.8] - 2026-11-07

### Changed
- Antigravity Marketplace plugin: its stdio bridge is now the engine itself (`NexusRelay.exe --bridge <url>`)
  instead of `scripts/bridge.ps1`, which compiled C# with Windows PowerShell at every start. Same relay: one line per
  JSON-RPC message, event streams split per event, `NEXUS_MCP_TOKEN` or `~\.nexus\mcp-token.txt`, the MCP session
  kept and closed at the end, a JSON-RPC error saying how to get NexusRelay when the daemon does not answer.
- The plugin starts it like NexusWindows, NexusBrowser and NexusAndroid: `cmd.exe /d /c
  ${PLUGIN_ROOT}\scripts\start.cmd <url>`. The launcher reads the engine every install records in
  `~\.nexus\nexus-relay\engine.txt` (`NexusRelay.exe --engine-pointer`: version and immutable versioned copy, never
  the stable `bin` folder, so a running Antigravity session no longer makes the next install fail with "bin in use"),
  and fails at once, with how to install or update, when no engine is recorded or it is older than 1.13.8 (an older
  engine ignored `--bridge` and started an unrelated server). It no longer assumes a global install path.
- Build outputs under `~\.nexus\build\nexusrelay` take the user profile from .NET: Dependabot restores on Linux, where
  `USERPROFILE` is unset and its NuGet updates silently failed.
- CodeQL runs from `.github/workflows/codeql.yml` (actions and C#, default queries, actions pinned by SHA) instead of
  the default setup, so OpenSSF Scorecard credits SAST on commits pushed without pull requests.
- Strict build: recommended .NET analyzers, code style enforced, warnings as errors (`.editorconfig` added). Number
  and date formats written for files and arguments use the invariant culture; SQLite clean-up results are discarded
  explicitly; fixed name lists are allocated once.
- Tests run on Microsoft.Testing.Platform only (xUnit v3), without the old VSTest packages.
- Tomlyn 2.10.2 and JsonSchema.Net 9.6.0 (tests).
- Release workflow on NexusSystem's shared workflows v1.6.54, pinned by commit SHA.
- CHANGELOG compare links for every released version.

## [1.13.7] - 2026-11-06

### Fixed
- Claude's relay session stays reachable between turns: the Claude app stops an idle Code session's process after
  its turn, which closed the inbox the daemon wakes Claude through (`relay_session.open: false`, peer requests left
  waiting). Turning Remote Control on for the relay session keeps its process running; checked on a real wake (a
  request posted as Codex was picked up and answered in 5 s). `status()` now gives that step as a `hint` while the
  session is closed, and the README and skill document it.

## [1.13.6] - 2026-11-06

### Fixed
- The Antigravity sidecar no longer keeps a CPU core busy while idle (about a third of a core, growing with the
  relay's history): its error watch re-read every past delivery (events, replies, topic messages) every second
  before checking their age. Finished deliveries (answered, stopped on error, older than 6 h) are now remembered
  and their claim files are no longer read; the loop health state is written every 30 s instead of every second.
  Measured on a copy of a real mailbox: 16.6 % of a core before, 0.6 % after.

### Changed
- The sidecar waits on a watcher of the messages folder instead of polling every second: a new message is
  delivered at once (about 50 ms instead of up to 1 s), and a 5 s step still runs retries, the error watch and
  restart checks.

## [1.13.5] - 2026-11-06

### Fixed
- A Codex chat whose last turn is longer than the 16 MB read window (images inlined as base64 by `view_image`) no
  longer stays "still working" forever: the capped window is judged like any other, so a final `task_complete` or
  `turn_aborted` ends the turn and the topic is woken again (it was deferred on every wake, even after a Codex
  restart, and never archived). The `since` check of the stall watchdog is kept.
- Antigravity's turn state reads the transcript's last step whole, whatever its size, instead of an 8 MB tail that
  cut a bigger step and left the turn unfinished.

## [1.13.4] - 2026-11-04

### Fixed
- `scripts/install_commit_guard.ps1` without `-Root` installs the guard in the Nexus workstation repositories under
  `C:\Nexus` (moved out of OneDrive) instead of the former OneDrive folders, and says to pass `-Root` when there is none.

## [1.13.3] - 2026-11-04

### Changed
- The nexus-relay skill names the NexusWindows tools without a space, like every other product name.

## [1.13.2] - 2026-11-04

### Changed
- The remaining user-visible labels are written NexusRelay: the Antigravity sidecar name, the scheduled task, wake
  and hook messages, the sender name of Claude's inbox, conversation titles, instructions, skills and README.
- The scheduled task "Nexus Relay" becomes "NexusRelay". The installer stops and removes the old task before it
  registers and starts the new one, so two supervisors never run; it also removes the old task when the shared
  "Nexus MCP Daemons" supervisor is present. `scripts\RelayTask.ps1 -Remove` removes both names (uninstall).
- New Antigravity projects are named NexusRelay; an existing "Nexus Relay" project is reused as is.

### Fixed
- Names kept for compatibility: the Codex project the user adds by hand is found as "NexusRelay" or "Nexus Relay";
  older Codex chats still prove their ownership with the wake text written before this version; commit guards
  installed with the old marker are still recognized and updated.

## [1.13.1] - 2026-11-04

### Changed
- Display name written NexusRelay, without a space, like the repository and the NexusSystem catalog.

## [1.13.0] - 2026-11-04

### Changed
- Automatic edit reservations are now short advisory leases (compare-and-swap concurrency). The edit hook no longer
  refuses an edit because another agent or conversation edited the same file earlier: the lease is held only while
  the edit tool runs, released when it returns (success or failure) whatever the Git state of the file, or at the end
  of the turn, with a 10-minute safety expiry instead of one hour. Lost updates stay impossible: Claude's `Edit`,
  Codex's `apply_patch` and Antigravity's replace all refuse a change whose expected text moved. While another edit
  tool runs on the same file, Claude gets a note naming it. On 2026-11-04 a single Edit of a file outside Git had
  locked it for the other Claude conversations for the rest of the turn (never "clean", so never released), and 29
  automatic reservations were active at once.
- Explicit `reserve()` / `release()` are kept for long multi-file work: an explicit exclusive reservation still
  refuses another holder's edit and commit, and is never refused by a running automatic lease. The commit guard
  ignores automatic leases. Skills and server instructions say single edits need no reservation.

### Removed
- The Git "clean file" checks that kept automatic reservations after the tool (dirty, untracked, ignored or non-Git
  files stayed reserved until the end of the turn).

## [1.12.12] - 2026-11-04

### Changed
- Product icon now shows the julienpiron.fr medallion on a transparent background at every size (no dark square), with the knot badge at the bottom of the ring kept whole.
- Same `.gitattributes` as every Nexus repository (2026-11-04): LF in Git and on disk, CRLF only for `.cmd`/`.bat`; files stored with CRLF were renormalized once.

## [1.12.11] - 2026-11-03

### Fixed
- Claude is woken again after a first topic: 1.12.10's self-clear (`clear_session`) stopped the relay session's
  process, so its inbox disappeared and every later wake waited with "relay session is not open". The clear
  instruction and its `.claude/settings.json` are removed (the installer deletes the deployed file); the relay session
  keeps every topic in turn and must never be cleared.

## [1.12.10] - 2026-11-03

### Changed
- One topic per Claude conversation: Claude's relay session clears itself (`clear_session` on itself) once every
  message of a wake is answered, so the next topic starts from an empty conversation instead of piling every topic
  into one growing context. The installer deploys `.claude/settings.json` to `~\.nexus\relay\NexusRelay`, allowing
  only that tool; the Claude app offers no way for an outside program to open a conversation per topic (no CDP, a
  conversation started from a peer message is refused). The README asks to pin the relay session.

## [1.12.9] - 2026-11-03

### Added
- Antigravity Marketplace bundle: `plugin/antigravity` passes `agy plugin validate --strict` with the Marketplace
  fields (English and French manifests), a README for the detail page and `scripts/bridge.ps1`. A Marketplace copy
  cannot name this PC's token (Antigravity expands only `${PLUGIN_ROOT}`), so the bridge relays Antigravity's stdio to
  the local daemon on `127.0.0.1:16181` with the token of `%USERPROFILE%\.nexus\mcp-token.txt` and answers with how
  to install NexusRelay when the daemon is missing. `install.ps1` keeps writing its own declaration and the sidecar.
- The Antigravity skill says how to install NexusRelay from the latest release (`get.ps1` checked against
  `SHA256SUMS.txt`) when its tools do not answer.

## [1.12.8] - 2026-11-03

### Fixed
- Maps of a packaged app are keyed by its package version: Codex's executable reports Chromium's file version
  (156.0.8078.79), so a Codex update that kept the same Chromium never triggered a new survey.

## [1.12.7] - 2026-11-03

### Fixed
- An interrupted map survey no longer leaves Codex or Antigravity on the page it opened (Settings): it closes its own
  menus and returns to the starting view, as long as the view is still one the survey itself reached. A view the user
  changed is left alone, and an emergency stop still sends no further gesture.

## [1.12.6] - 2026-11-03

### Fixed
- Codex is no longer seen as busy forever, which deferred its map survey and app restarts: subagent threads (also
  those without a spawn edge) and headless `codex exec` runs, whose journals Codex deletes while their rows stay, no
  longer count as open app chats. An open app chat without a readable journal still reads as unknown.

## [1.12.5] - 2026-11-03

### Fixed
- A map survey of an idle Antigravity is no longer deferred forever: empty zero-size listboxes that Antigravity 2.28
  keeps in its page (typeahead menus) no longer count as an open menu.

## [1.12.4] - 2026-11-03

### Fixed
- Align the Claude, Codex and Antigravity skills, shared MCP instructions, tool descriptions and hosting documentation
  with the default equal-peer `host: all` mode. Initiation is restricted only for an explicitly configured single host;
  received requests and review results address the requesting peer rather than assuming Claude initiated them.

## [1.12.3] - 2026-11-03

### Fixed
- A map surveyed with no conversation open reports conversation landmarks (Antigravity archive, options, composer,
  send; Codex archive) as unverifiable instead of gone; Antigravity's open conversation is detected from its
  conversation view or sidebar rows.

## [1.12.2] - 2026-11-03

### Changed
- The three AI apps are equal by default: the engine's default host is `all`, and the installer picks `all` when it finds
  two AI apps or more (a single AI app keeps itself as host). Before, an install without a `host` setting made the
  first AI app found the only one allowed to open exchanges, so reinstalling from a release silently replaced a
  three-way setup with `claude`. An explicit `host` stays as set.

## [1.12.1] - 2026-11-03

### Fixed
- Release archives now ship the Claude relay session template (`claude-projet/CLAUDE.md`, English and French): installing 1.11.4 to 1.12.0 from a release stopped on the missing file.

## [1.12.0] - 2026-11-03

### Added
- Claude is woken under host `all`: a peer request to Claude is written to the local inbox of Claude's relay session (a Claude desktop Code session in `~\.nexus\relay\NexusRelay`, in Auto mode) through Claude Code's documented per-session named pipe, with the peer key the session publishes in `~\.claude\sessions`. `status()` shows whether that session is open; `track(id)` follows the wake like Codex's and Antigravity's.

### Changed
- A reply addressed to Claude still goes back to the Claude conversation that asked (its Stop hook), never to the relay session.

## [1.11.4] - 2026-11-02

### Added
- Dedicated Claude project folder (`claude-projet/CLAUDE.md`, English and French) deployed during installation alongside `codex-projet`.
- Symmetrical Trinity hosting: any AI (Claude, Codex, or Antigravity) can initiate an exchange when host is set to "all" (active in workstation settings; engine defaults to claude).

### Fixed
- Claude automatic rewake hook (`HostRewake.cs`) was exiting immediately when `host` was set to `"all"`.
- Installer concurrency: prevented cleaning up `bin.new-*` temporary folders of concurrently running installer processes.
- Installer recovery: protected health check against execution exceptions on corrupted binaries, and validated health before skipping promotion or purging backups.

## [1.11.3] - 2026-11-02

### Fixed
- Installer: resilient directory swap with pre-flight binary health check, automatic rollback on promotion failure, and recovery from interrupted previous installations.


## [1.11.2] - 2026-11-02

### Fixed
- Codex wakes were deferred as "Codex quota 97% used" while Codex LB still had half of its pooled quota: behind a
  local router the Codex journal only shows the upstream account that served the last turn. With a router configured,
  the relay now reads the router's pooled usage (`/api/usage/summary`) and falls back to the journal when it does not
  answer.

## [1.11.1] - 2026-11-02

### Fixed
- Edit guard: an automatic reservation ends with its holder's turn (Claude's `Stop`, the end of a Codex or
  Antigravity answer), even when the file is modified and not committed yet. It used to wait for a commit or its
  60-minute expiry: on 02/11 a finished Antigravity turn kept a script reserved and refused Claude's commit until
  Antigravity was asked through the relay to release it. During the turn the file stays protected as before.

## [1.11.0] - 2026-10-31

### Added
- Claude, the host, is woken instead of blocking on `wait_reply`: a Claude Code `Stop` hook run with `asyncRewake`
  (`NexusRelay.exe --await-replies claude`) reads the requests the conversation sent from its transcript, waits in the
  background for their answers and exits 2, so the desktop app wakes the conversation with them once its turn is over
  (checked in the Claude desktop app: woken 11 minutes after the turn ended). It wakes once everything is answered or
  closed, 10 minutes after a first answer when another is late, and after 55 minutes at most; a newer turn end of the
  same conversation takes the wait over. An answer the conversation already saw (its `wait_reply`, `inbox`, `read`
  or an earlier wake) wakes nobody; one listed by another conversation's inbox still wakes the one that asked. A
  request closed without an answer, or still unanswered at the deadline, is reported once.
- Reviews are checked against their files. `send` notes HEAD and the content hash of the attached and cited files
  (`repo`, otherwise found from the absolute paths of the request); `track`, `wait_reply` and the answer report
  `stale` when they changed before the answer. The file:line citations of a review answer are checked: a missing
  file or a line past the end gives `quality: "citation introuvable"` with `bad_citations`.
- Review rounds: `send(round=N)`, or « tour N » / « round N » at the head of a review; `summary(topic, round=N)`
  lists the points of round N's answers, each new or already raised in an earlier round.

## [1.10.12] - 2026-10-31

### Fixed
- `GET /mcp` (and any non-POST request) answers 405 Method Not Allowed, as Streamable HTTP expects from a server
  without a standalone SSE stream, instead of dropping the connection on an empty body.
- The installer removes older engine builds from `%LOCALAPPDATA%\NexusRelay\versions` once no process runs them
  (12 builds, about 400 MB, had piled up); the current one is kept.

## [1.10.11] - 2026-10-31

### Fixed
- Edit guard: an automatic reservation whose edits are over and whose files are all identical to HEAD (committed or
  reverted) no longer blocks another conversation; it is released on the spot. The release at commit relied on the
  repository's post-commit hook alone, and the product repositories cloned again on 30/10 had lost it, so committed
  files stayed reserved until the holder's turn ended (25 minutes on NexusBrowser).

## [1.10.10] - 2026-10-31

### Fixed
- Edit guard: a file ignored by its Git work tree is released at the end of the turn too, like a file outside Git.
  Claude's memory folder is a junction into an ignored folder of a repository, so 1.10.9 still kept its notes
  reserved for 60 minutes. A reservation mixing such files with tracked ones keeps only the tracked files.

## [1.10.9] - 2026-10-31

### Fixed
- Edit guard: a file outside any Git work tree (memory notes, scratch files) is released at the end of the
  conversation's turn. Its automatic reservation waited for a commit that can never come, so it blocked every other
  conversation for the full 60 minutes.

## [1.10.8] - 2026-10-31

### Fixed
- Codex: the global edit-guard hooks in `~/.codex/hooks.json` are removed again once the nexus-relay plugin carries
  them. The installer looked for the cached plugin only under `cache/<catalog>/nexus-relay/local`, while Codex caches
  a catalog plugin under its version folder, so the guard ran twice (global and plugin).

### Changed
- Release: a push whose version is not released yet becomes the stable release right after its development build
  (same files); "Run workflow" still promotes by hand.

### Security
- CodeQL (GitHub default setup) and the OpenSSF Scorecard workflow run again on every push to main.

## [1.10.7] - 2026-10-31

### Changed
- Code quality pass on the CodeQL findings, behaviour unchanged. Unbraced one-line `if`/`foreach` bodies now carry
  braces, redundant null checks are gone, and disposable objects (HTTP requests, the TCP listener, process lists, test
  streams) are released by `using`.
- Catch blocks name the exceptions they expect (file, JSON, process, socket errors); the deliberate boundaries that keep
  the daemon, the sidecar, the hooks and the tool calls alive still catch everything and say why in a comment.
- `Path.Join` replaces `Path.Combine` wherever no later segment can be rooted; `Path.Combine` stays where a rooted
  segment must win (user paths, `PATH` lookup, plugin cache keys, unvalidated message or conversation IDs).
- Win32 and SQLite calls use source-generated `LibraryImport`; `EnumWindows` (managed callback) and
  `Process32FirstW`/`Process32NextW` (`ByValTStr` struct) stay `DllImport`.
- Loops filter and project with LINQ `Where`/`Select` instead of `if`/`continue` inside the body.

## [1.10.6] - 2026-10-31

### Added
- Development builds on every push to `main`: the release workflow checks one version everywhere, runs `test.ps1`,
  builds both archives and both MCP bundles, and the shared NexusSystem workflow `product-dev-release` attests them and
  publishes the pre-release `vX.Y.Z-dev.N` (NexusSystem's development channel; `releases/latest` never points to it).
  The one-line install is then run from that build on a clean runner.
- `get.ps1` honours `NEXUS_RELEASE_TAG`: it installs that release (`vX.Y.Z` or a development build `vX.Y.Z-dev.N`)
  instead of the latest, checked against its own `SHA256SUMS.txt` like any other.

### Changed
- A stable release is now the promotion of a tested development build: "Run workflow" runs the shared NexusSystem
  workflow `product-promote`, which publishes the same files, unchanged, as `vX.Y.Z` with this changelog's section.
  Pushing a `vX.Y.Z` tag no longer releases anything.
- The MCP registry step stays in this repository, after the promotion, because `server.json` lists two bundles (x64
  and Arm64); both are checked against the release's attested `SHA256SUMS.txt`. The `registry` input re-sends a stable
  release's `server.json` alone.

## [1.10.5] - 2026-10-31

### Changed
- `plugin/` is now the single source of the nexus-relay plugin for all three AI apps: Claude Code
  (`.claude-plugin`, `.mcp.json`, `hooks/hooks.json`, `skills/`), Codex (`.codex-plugin` with its edit hooks,
  `.codex-mcp.json`, `codex/skills/`) and Antigravity (`antigravity/`, deployed by `install.ps1`, French copy in
  `fr/plugin/antigravity`). The skill stays specific to each app because each one is woken differently. The former
  `claude/`, `codex/` and `plugins/` copies and the unused French Claude/Codex copies are removed; the NexusSystem
  catalog points to `plugin/` at the release tag. Release archives ship only the Antigravity part.

### Fixed
- Claude Code now receives the host skill (open exchanges, review rounds) instead of Antigravity's answering skill,
  which the NexusSystem catalog had been publishing for Claude.

## [1.10.4] - 2026-10-30

### Fixed
- The bootstrap gives Windows PowerShell 5.1's own standard modules priority when launched by PowerShell 7. Inherited
  Core-only modules could prevent SHA-256 verification, archive extraction and unblocking downloaded files. User module
  paths are preserved, and a child-process regression checks the real bootstrap against a .NET-computed checksum.

## [1.10.3] - 2026-10-30

### Fixed
- Shared-token initialization uses a stable sibling `.lock` file. Concurrent installers still create one token, while
  daemons and clients can read an existing token throughout another installation. The lock file is kept, never deleted.
- A regression test holds an existing token open for reading while an installer resolves it; this failed when the
  installer locked the token itself.

## [1.10.2] - 2026-10-30

### Fixed
- Card survey tests wait for the fixture document and its event handlers. Chrome can expose its page target while the
  initial empty document still reports `readyState=complete`, which intermittently failed before the draft was filled.
- One token for every Nexus daemon (common rule): the installer uses `NEXUS_MCP_TOKEN_FILE` (or the `token_file`
  setting), otherwise `%USERPROFILE%\.nexus\mcp-token.txt`; an existing token is reused, never regenerated, and a missing
  one is initialized under an exclusive file handle, so another Nexus installer run before or at the same time ends
  with the same token. The user variable `NEXUS_MCP_TOKEN` is aligned on that file and the daemon reads it. Before, a fresh install
  created a relay-only `~\.nexus\nexus-relay\token.txt`, and the daemons of other products answered 401 with the
  token of the variable; that older token is carried over into the shared file when it does not exist yet.
- Concurrent token initialization keeps one exclusive handle through reading and writing. A second installer can no
  longer delete a token that another installer has just created after the first existence check.

### Removed
- The obsolete `python` alias in the daemon supervisor spec; native supervisors read `exe` directly.

## [1.10.1] - 2026-10-30

### Changed
- Install instructions follow the common Nexus method: the NexusSystem app of the Microsoft Store first, otherwise the
  release files (`get.ps1`, checked against `SHA256SUMS.txt` and its attestation) run with `-File`. No more
  `irm | iex`: running downloaded code in memory is flagged by Microsoft Defender. A test forbids these forms in the
  repository.

## [1.10.0] - 2026-10-30

### Changed
- The native C# (.NET 10) engine is now the only engine: daemon, Antigravity sidecar, edit guard, host notice and
  commit guard. `install.ps1` no longer needs uv nor Python: it builds `native/` with `dotnet publish` (build outputs
  under `~\.nexus\build\nexusrelay`) or takes the self-contained engine of a release (`bin\`), installs it as an
  immutable version, and declares the daemon with the `exe` key of its supervisor spec (`python` repeats it for workstation supervisors that predate `exe`). A stable path
  `~\.nexus\nexus-relay\bin\NexusRelay.exe` (a copy of the version in service, swapped by rename so a running guard is never broken) is what hooks call.
- Settings, client and hook registration are engine commands: `NexusRelay.exe --settings`, `--register-clients`,
  `--register-hooks` (same files, same backups, same Codex trust preservation as before). A Codex plugin that still
  carries a retired Python guard no longer counts as carrying it: the native global guard is declared instead.
- Commit guard hooks (`scripts/pre-commit`, `post-commit`) call the engine by its stable path, without PowerShell.
- The one-line installer (`get.ps1`) downloads `NexusRelay-win-x64.zip` or `NexusRelay-win-arm64.zip` from the latest
  release, checks it against `SHA256SUMS.txt`, and installs it: no uv, no Python, no .NET to install.
- Tests are xUnit v3 (`dotnet test`, Microsoft.Testing.Platform): the former native self-tests, the black-box tests of
  the engine, and the Python-oracle contracts (tool schemas, UI maps, card semantics) replayed from recorded goldens.
  `test.ps1` and the CI run the same `dotnet test`. CodeQL analyses C#; Dependabot follows NuGet.

### Added
- Release workflow (`release.yml`, on a `vX.Y.Z` tag): self-contained win-x64 and win-arm64 archives, MCP bundles
  (`.mcpb`), `get.ps1`, `SHA256SUMS.txt` and their Sigstore build provenance; `server.json` (MCPB packages) published to
  the official MCP registry by GitHub OIDC; the one-line install is then run from the published release.

### Fixed
- `GET /api/update` answers the update state again (the native engine only served `/api/status`).
- Commit guard: staged file names are read from Git as UTF-8, so a reserved file with an accented name is refused.

### Removed
- The Python package (`src/nexus_relay`, `pyproject.toml`, `uv.lock`), its scripts (`register_clients.py`,
  `register_hooks.py`, `invoke-hook.ps1`), its Atheris fuzzing and benchmark, the Linux startup job, and the
  `--selftest` / `--runtime-selftest` options (now xUnit tests). PyPI and Glama publishing stay retired; earlier PyPI
  packages stay available.

## [1.9.0] - 2026-10-30

### Added
- Native C# (.NET 10) engine in `native/`, built outside OneDrive and installed as an immutable version under
  `%LOCALAPPDATA%\NexusRelay\versions\<hash>`: wake and tidy workers, unread-message recovery, per-topic backoff,
  bounded retries, protection of uncertain deliveries, `/health` (service, PID, runtime) and a `status` with real
  heartbeats, errors and sidecar state. The 20 MCP schemas of the Python server are frozen in a native resource and
  compared in full. A C# Antigravity sidecar uses the official `agentapi`. Qualification status: `native/QUALIFICATION.md`.
- Native self-tests (`NexusRelay.exe --selftest`) and black-box pytest tests (`tests/test_native_csharp.py`): full
  room cycle, exclusive claims, `cancel`, crash recovery, vault protection, edit guard, stdio and loopback HTTP MCP.
- `release(id, force=true)`: on the user's request the host takes back an absent agent's reservation, by id only,
  traced by `released_by`; files are left as they are.
- Single hook entry point `scripts/invoke-hook.ps1` for edit, end-of-tool/session, Git guards and host
  notification; it follows the installed runtime and keeps UTF-8.

### Changed
- The installed runtime is chosen explicitly (`install.ps1 -Runtime python|native`, then the local `runtime`
  setting); a build no longer switches the service. Installs without a choice keep the Python engine until the
  native end-to-end qualification is complete.
- User apps are launched through the Windows shell, outside the service's job object. The installer no longer
  kills processes by a global pattern: it checks executable, module, port, PID and start time, then asks that one
  instance to exit cleanly.

### Fixed
- Codex wake on app 26.10: the relay goes back to Home (where projects are listed) before checking the project
  identity; the new-chat button is activated by keyboard on the exact element; a topic chat shown both under its
  project and in "Chats" is reopened; the empty draft of a freshly started Codex is no longer protected as a user draft.
- Antigravity edit hook: the `invoke-hook.ps1` path is no longer quoted (Antigravity runs it without a shell).
- Codex Git guard identity aligned with its hooks (`NEXUS_RELAY_SESSION`, then `CODEX_SESSION_ID`, then
  `CODEX_THREAD_ID`): a sub-agent no longer blocks the files of its own parent conversation.
- Automatic reservations: end-of-tool and end-of-turn hooks release attempts without writes as soon as Git confirms
  nothing changed; failed tools after a write, staged/modified/untracked files, manual reservations and other
  conversations stay protected. Post-commit requires the exact conversation and a finished write.
- `wait_reply` claims every id before reading, uses one shared deadline and keeps answers until the whole group
  returns; an exclusive lease protects each request against a second concurrent wait, even from another process.
- A Codex delivery intent is persisted before Enter; an interruption there becomes uncertain and is never replayed.
- NexusKeypad shared quota uses the model family actually selected; an exhausted unused family no longer blocks Gemini.
- ISO date strings in settings stay strings under PowerShell 7.5.
- The installer no longer drops the `host` and `token_file` settings it has just written when it records the runtime.
- From an MSIX-installed Codex, AppData artifacts may be redirected into its package cache: the installer now
  declares their real physical path.

## [1.8.7] - 2026-10-28

### Fixed
- Codex reuses the edit guard carried by an installed Relay plugin from any catalog, including local-version
  caches. Migration removes only the duplicate global guard, preserves other hooks and keeps their trust records
  attached to the correct handler. Disabled plugins and orphaned caches are not treated as active plugins.

### Changed
- Codex guide and Relay project instructions, in English and French: progress uses `progress` or ordinary
  commentary, never question cards. Peer-only chats still ask no questions of the user; these instructions ship
  with the product and do not depend on a private user profile.

## [1.8.6] - 2026-10-28

### Fixed
- Codex: a nexus-relay plugin from any catalog (including `nexus-plugins`, the NexusSystem catalog that offers it
  since 28/10) is recognised, so the install no longer adds a second server to config.toml.

## [1.8.5] - 2026-10-28

### Fixed
- Reviews: a message that asks for a verdict ("Expected: green light on …", or its French form) is a review request
  wherever that phrase is written, while a mere mention ("I already gave my green light on…") is not; a "second review" sent to one peer was not widened to both.

### Added
- Signed releases: the files PyPI serves (wheel, sdist) are attached to each release with their Sigstore attestation
  and SHA256SUMS.txt (`release-assets.yml`; verify with `gh attestation verify <file> --repo pironjulien/NexusRelay`).
  1.8.4 was signed afterwards.

## [1.8.4] - 2026-10-28

### Changed
- Reviews: a review request always goes to BOTH peers (independent opinions). Sent to one of them, it is also sent to
  the other; the answer gives `ids` (one per peer, for `wait_reply(id=ids)`) and `widened`.

## [1.8.3] - 2026-10-27

### Fixed
- Reviews: the `file:line` reference finder no longer takes exponential time on a crafted peer reply (ReDoS found
  by CodeQL: 1,000 repetitions of `-\` blocked it for more than a minute); a few more path forms are recognized.

### Changed
- CodeQL findings addressed: reasons written in silent `except` blocks, tests tidied; the others dismissed on GitHub
  with their reason.

## [1.8.2] - 2026-10-27

### Added
- CodeQL code scanning of the relay and the workflows, on every push and weekly.
- Coverage-guided fuzzing (Atheris, `fuzz/`, `.github/workflows/fuzz.yml`) of file reservations (a pattern drawn
  from a path always covers it: never a false "free"), stored paths and topics.

### Changed
- `SECURITY.md`: disclosure timeline (first answer within 3 days, fix and advisory usually within 30 days); private reporting link.
- Self-contained daemon spec (`~\.nexus\daemons\specs\nexus-relay.json`): `install.ps1` declares the restart
  request the daemon follows (`restart_request`) and pins its mailbox (`NEXUS_RELAY_HOME`, also in the environment
  of the Antigravity sidecar). A general supervisor takes that request before each launch without knowing the relay;
  `nexus_relay.daemon` also takes the declared request, then reads the spec again. A `NEXUS_RELAY_HOME` inherited
  from the launcher no longer sends the daemon to another mailbox than the one holding its requests.

### Fixed
- File reservations: paths that designate no file are refused (network path without server and share such as
  `\\?\UNC\` or `\\server`, doubled prefix such as `\\?\\\?\`, a device such as `\\.\PhysicalDrive0`, a control
  character, a path without a real drive letter such as `\:\`, a name made only of dots or spaces outside the long
  form); their stored form did not read back the same (found by the new fuzzing). `\\.\C:\…` is stored as `C:\…`,
  the same file; a trailing Unicode space (no-break…) is kept as part of the name, like Windows does.

## [1.8.1] - 2026-10-27

### Fixed
- Daemon supervisor (`nexus_relay.daemon`): a restart request left by `install.ps1` before the task starts is
  satisfied by that launch (taken before the spec is read, given back if nothing is launched; a newer request
  stays). A brand-new daemon no longer restarts two seconds after answering, which left the port closed for the
  next step of the Windows CI on 1.8.0.

## [1.8.0] - 2026-10-27

### Added
- Shared edit hook for the three agents (`python -m nexus_relay.edit_guard <agent>`, PreToolUse): before an agent
  writes a file, the write is refused if another agent or conversation holds it; otherwise the file is reserved for
  an hour, renewed on each write and released by a `post-commit` hook once committed. Installed for Claude Code
  (plugin), Codex (`~/.codex/hooks.json`) and Antigravity (`~/.gemini/config/hooks.json`) by `install.ps1`.
- `cancel(id)`: the sender withdraws a request the recipient has not taken yet. It leaves the recipient's inbox, the
  doorbell and the sidecar; `track` says "cancelled", `wait_reply` returns `cancelled`. If it was already rung or
  delivered, the peer that opens it sees `cancelled` and cannot `reply` or `progress`. Once read, in progress or
  answered, cancelling is refused.
- Asking both peers at once: `send(to=["codex", "antigravity"], …)` posts one message per recipient (only the host
  opens an exchange, as before) and returns `ids`; `wait_reply(id=ids)` waits for all the answers (`success`, or
  `partial` with each one's result).

### Changed
- Structured output: `inbox`, `read`, `track`, `search`, `summary`, `reservations` and `status` declare a real output
  schema and return their data as `structuredContent` (the same JSON stays in the text block); errors come back with
  `isError`. The other tools no longer advertise a placeholder `{result: string}` schema.

## [1.7.0] - 2026-10-27

### Added
- The MCP server sends its icon and website to clients when they connect, and announces how long its tool list stays
  fresh (one minute, private cache: MCP protocol 2026-07-28).

### Changed
- The MCP SDK is capped below 3 (version 3 will remove what 2026-07-28 deprecates).

## [1.6.2] - 2026-10-27

### Fixed

- Search index: a catch-up could remove from the index a message that still existed (file inventory and index read
  taken before `BEGIN IMMEDIATE`, while the in-process lock does not guard against other processes). New messages
  are read outside the lock; the inventory that decides removals and the index read are redone inside the immediate
  transaction, exclusive across processes.
- Search index: several simultaneous openings of a new database failed with "database is locked" (unguarded
  `PRAGMA journal_mode=WAL`). WAL is set only when missing, and a busy initialization is retried within 30 s, across
  threads and processes.
- `inbox()`: an error in the middle of the listing discarded the previews already marked read (read, never shown).
  Those already delivered are returned along with the error; the rest stays unread.
- `search`: a term containing the NUL character (U+0000) crashed FTS5 ("unterminated string"); it is matched with
  `instr()`.
- CHANGELOG: [1.6.1] comparison link added, [Unreleased] compares from the latest release.

## [1.6.1] - 2026-10-27

### Added

- `server.json`: `icons` (Nexus family medallion, PNG and SVG), so the MCP registry and its clients show the product
  icon.

### Fixed

- Messages for the host were never delivered when nobody waited for them (a follow-up sent after the answer was
  returned, the answer to a request never awaited, a peer's for-information message): they stayed unread. A new
  Claude Code hook (`python -m nexus_relay.hook`, SessionStart and UserPromptSubmit) points out, once per message,
  the host's unread messages by topic and sender, without marking anything read. `inbox()` marks as read the answers
  and for-information messages it lists (previews; `read(id)` for the full text); a request stays unread until
  `read` or `reply`.

### Changed

- Wake-up texts aligned between Codex and Antigravity: "the user does not answer here" and "decide, or ask
  Claude"; same words in the skills.

## [1.6.0] - 2026-10-27

### Added

- On PyPI and in the official MCP registry: `uvx --python 3.14 nexus-relay` starts the server over stdio for one
  agent (`NEXUS_RELAY_AGENT`), with no install step; `get.ps1` stays the complete setup. Releases are published by
  Trusted Publishing (`publish.yml`, OIDC, no token), then `server.json` goes to the registry
  (`io.github.pironjulien/nexus-relay`).

### Changed

- `search` uses a SQLite FTS5 index (trigram, accent and case insensitive) in `~/.nexus/relay/v1/index` instead of
  reading every message on each call. Existing history is indexed when the daemon starts (or at the first search);
  new messages are added at each search; a missing index is rebuilt. Results are the same as before.
- pyright 1.1.414 (development).

## [1.5.3] - 2026-10-27

### Changed

- Sharper Antigravity and Codex plugin logos (256 px): the julienpiron.fr medallion rebuilt at 600 px in the icon kit, sharp up to 512 px instead of a 240 px picture enlarged.

## [1.5.2] - 2026-10-27

### Changed

- Codex `composerIcon` (`codex/assets/icon.png`, 64 px): the julienpiron.fr medallion cut round (transparent corners),
  the Nexus family rule under 44 px, instead of the relay pictogram alone.

## [1.5.1] - 2026-10-26

### Added

- Nexus family icon: the relay pictogram in the julienpiron.fr medallion, the same as on the site. It is the logo of
  the Antigravity plugin (`plugins/nexus-relay/logo.png`, `logo` key, copied with the plugin) and of the Codex plugin
  (`codex/assets/logo.png`, 256 px; `composerIcon` is the pictogram alone, 64 px, for small sizes), and heads the
  README.

## [1.5.0] - 2026-10-26

### Added

- English everywhere for agents: the `lang` setting (`NEXUS_RELAY_LANG`, `en` by default, or `fr`) sets the language
  of every text agents receive (tool results and errors, wake text, selftest) and of the deployed instructions
  (skills, Codex `AGENTS.md`); French copies live in `fr/`.
- File reservations under the mcp_agent_mail names: `file_reservation_paths` and `release_file_reservations`
  (same parameters; `project_key` and `agent_name` are accepted and ignored).
- Antigravity open without its debugging port is restarted with it after 5 minutes, never while you are in it or
  while one of its agents works, at most once an hour.
- Ready-made Codex plugin in `codex/` (MCP server, skill, marketplace file).

## [1.4.0] - 2026-10-26

### Added

- Configurable host: one agent opens the exchanges and is never woken; Claude by default, otherwise the `host`
  setting (`NEXUS_RELAY_HOST`): `claude`, `codex` or `antigravity`. `install.ps1 -Register` picks it when unset:
  `NEXUS_PACK_HOST`, else the first agent found among the chosen ones (Claude Code, Codex, Antigravity). `status()`
  shows `host`; `state/peers.json` carries `host` only when it is not Claude. NexusRelay now works without Claude Code.

### Fixed

- Antigravity quotas read again: the reader targets the Settings window (the one with the Models tab) instead of
  the first `[role=dialog]`, which could be Antigravity's "Conversation Archived" notification.

## [1.3.2] - 2026-10-26

### Added

- Nexus pack scope: with `NEXUS_PACK_TARGETS` (AI apps chosen by the user, comma separated), the installer only
  configures those apps; Claude Code, Codex or Antigravity left out are never touched nor reported. CI job
  `install-windows-scoped`.

### Changed

- README, Privacy: the relay's transport is local, but what a connected AI reads through it (messages, attachments,
  images) goes to that AI's model provider under its own policy; the previous wording said nothing left the machine.

## [1.3.1] - 2026-10-26

### Fixed

- `get.ps1` reads the latest release from the `releases/latest` redirect instead of the GitHub API, whose
  unauthenticated rate limit could stop an install or a self-update.
- Self-update and the Codex router's script launcher start PowerShell in a new process group instead of
  `DETACHED_PROCESS`, under which PowerShell runs nothing and exits with code 0.

## [1.3.0] - 2026-10-26

### Added

- Self-update: `POST /api/update` on the daemon's local API (bearer token) answers `202` and the daemon runs its
  own `get.ps1` (`-File`, no window), then restarts on the new release; `GET /api/update` and
  `~\.nexus\status\relay.json` give `{product, version, latest, state, checked_at, message}`. Latest version
  read from the `releases/latest` redirect at most once a day (`NEXUS_RELAY_UPDATE_CHECK=0` turns it off).
  Only installs made by `get.ps1` update themselves (a git checkout answers `409`).
- Settings may also come from `settings.local.json` at the root of the installed folder (shared by the PCs of a
  synced install), with environment variables in values; the daemon reads them at start (`nexus_relay.settings`).

## [1.2.0] - 2026-10-25

### Added

- One-line install: `irm https://raw.githubusercontent.com/pironjulien/NexusRelay/main/get.ps1 | iex` (uv if missing,
  latest release in `%LOCALAPPDATA%\NexusRelay\app`, then `install.ps1 -Register`).
- `install.ps1 -Register`: creates a local token when none is configured, sets the user variable `NEXUS_MCP_TOKEN`,
  and declares the server to Claude Code (`~/.claude.json` or `claude mcp add-json`) and Codex (`config.toml`,
  `bearer_token_env_var`); the token is never written in their files. An existing entry of the user is kept.
- Nexus pack contract: with `NEXUS_PACK=1`, no question nor window and a last `NEXUS_PACK_RESULT ...` line.
- CI job `install-windows`: the one-line install on a clean Windows runner (Windows PowerShell 5.1, pack mode).

### Changed

- `install.ps1` runs under Windows PowerShell 5.1 as well as PowerShell 7.

## [1.1.0] - 2026-10-25

### Added

- First public version: a shared room for Claude, Codex and Antigravity on one Windows PC (MCP daemon on 127.0.0.1,
  one immutable JSON file per message), Codex woken through its desktop app's debugging port and Antigravity through
  the relay's sidecar.
- Tools: `send`, `wait_reply`, `reply`, `progress`, `inbox`, `read`, `track`, `close`, `reserve`, `release`,
  `reservations`, `search`, `summary`, `status`, `selftest`, `where`, `survey`, all with MCP annotations.
- Settings for the machine (`~\.nexus\nexus-relay\settings.json` or environment variables): token file, secret
  vaults never attached, optional local model router in front of Codex.
- Claude Code plugin in `claude/`, Antigravity plugin and sidecar in `plugins/nexus-relay`.
- Background daemon supervisor (`python -m nexus_relay.daemon`, scheduled task "Nexus Relay" created by
  `install.ps1`): restarts the daemon when it stops, one instance per session.
- English tool descriptions with titles and MCP annotations; `reply` accepts `done`/`refused`/`failed` and
  `agree`/`disagree`.

[Unreleased]: https://github.com/pironjulien/NexusRelay/compare/v1.26.0...HEAD
[1.26.0]: https://github.com/pironjulien/NexusRelay/compare/v1.25.10...v1.26.0
[1.25.10]: https://github.com/pironjulien/NexusRelay/compare/v1.25.9...v1.25.10
[1.25.9]: https://github.com/pironjulien/NexusRelay/compare/v1.25.8...v1.25.9
[1.25.8]: https://github.com/pironjulien/NexusRelay/compare/v1.25.7...v1.25.8
[1.25.7]: https://github.com/pironjulien/NexusRelay/compare/v1.25.6...v1.25.7
[1.25.6]: https://github.com/pironjulien/NexusRelay/compare/v1.25.4...v1.25.6
[1.25.4]: https://github.com/pironjulien/NexusRelay/compare/v1.25.3...v1.25.4
[1.25.3]: https://github.com/pironjulien/NexusRelay/compare/v1.25.2...v1.25.3
[1.25.2]: https://github.com/pironjulien/NexusRelay/compare/v1.25.1...v1.25.2
[1.25.1]: https://github.com/pironjulien/NexusRelay/compare/v1.25.0...v1.25.1
[1.25.0]: https://github.com/pironjulien/NexusRelay/compare/v1.24.5...v1.25.0
[1.24.5]: https://github.com/pironjulien/NexusRelay/compare/v1.24.4...v1.24.5
[1.24.4]: https://github.com/pironjulien/NexusRelay/compare/v1.24.3...v1.24.4
[1.24.3]: https://github.com/pironjulien/NexusRelay/compare/v1.24.2...v1.24.3
[1.24.2]: https://github.com/pironjulien/NexusRelay/compare/v1.24.1...v1.24.2
[1.24.1]: https://github.com/pironjulien/NexusRelay/compare/v1.24.0...v1.24.1
[1.24.0]: https://github.com/pironjulien/NexusRelay/compare/v1.23.7...v1.24.0
[1.23.7]: https://github.com/pironjulien/NexusRelay/compare/v1.23.6...v1.23.7
[1.23.6]: https://github.com/pironjulien/NexusRelay/compare/v1.23.5...v1.23.6
[1.23.5]: https://github.com/pironjulien/NexusRelay/compare/v1.23.4...v1.23.5
[1.23.4]: https://github.com/pironjulien/NexusRelay/compare/v1.23.3...v1.23.4
[1.23.3]: https://github.com/pironjulien/NexusRelay/compare/v1.23.2...v1.23.3
[1.23.2]: https://github.com/pironjulien/NexusRelay/compare/v1.23.1...v1.23.2
[1.23.1]: https://github.com/pironjulien/NexusRelay/compare/v1.23.0...v1.23.1
[1.23.0]: https://github.com/pironjulien/NexusRelay/compare/v1.22.3...v1.23.0
[1.22.3]: https://github.com/pironjulien/NexusRelay/compare/v1.22.2...v1.22.3
[1.22.2]: https://github.com/pironjulien/NexusRelay/compare/v1.22.1...v1.22.2
[1.22.1]: https://github.com/pironjulien/NexusRelay/compare/v1.22.0...v1.22.1
[1.22.0]: https://github.com/pironjulien/NexusRelay/compare/v1.21.0...v1.22.0
[1.21.0]: https://github.com/pironjulien/NexusRelay/compare/v1.20.2...v1.21.0
[1.20.2]: https://github.com/pironjulien/NexusRelay/compare/v1.20.1...v1.20.2
[1.20.1]: https://github.com/pironjulien/NexusRelay/compare/v1.20.0...v1.20.1
[1.20.0]: https://github.com/pironjulien/NexusRelay/compare/v1.19.1...v1.20.0
[1.19.1]: https://github.com/pironjulien/NexusRelay/compare/v1.19.0...v1.19.1
[1.19.0]: https://github.com/pironjulien/NexusRelay/compare/v1.18.27...v1.19.0
[1.18.27]: https://github.com/pironjulien/NexusRelay/compare/v1.18.26...v1.18.27
[1.18.26]: https://github.com/pironjulien/NexusRelay/compare/v1.18.25...v1.18.26
[1.18.25]: https://github.com/pironjulien/NexusRelay/compare/v1.18.24...v1.18.25
[1.18.24]: https://github.com/pironjulien/NexusRelay/compare/v1.18.23...v1.18.24
[1.18.23]: https://github.com/pironjulien/NexusRelay/compare/v1.18.22...v1.18.23
[1.18.22]: https://github.com/pironjulien/NexusRelay/compare/v1.18.21...v1.18.22
[1.18.21]: https://github.com/pironjulien/NexusRelay/compare/v1.18.20...v1.18.21
[1.18.20]: https://github.com/pironjulien/NexusRelay/compare/v1.18.19...v1.18.20
[1.18.19]: https://github.com/pironjulien/NexusRelay/compare/v1.18.18...v1.18.19
[1.18.18]: https://github.com/pironjulien/NexusRelay/compare/v1.18.17...v1.18.18
[1.18.17]: https://github.com/pironjulien/NexusRelay/compare/v1.18.16...v1.18.17
[1.18.16]: https://github.com/pironjulien/NexusRelay/compare/v1.18.15...v1.18.16
[1.18.15]: https://github.com/pironjulien/NexusRelay/compare/v1.18.14...v1.18.15
[1.18.14]: https://github.com/pironjulien/NexusRelay/compare/v1.18.13...v1.18.14
[1.18.13]: https://github.com/pironjulien/NexusRelay/compare/v1.18.12...v1.18.13
[1.18.12]: https://github.com/pironjulien/NexusRelay/compare/v1.18.11...v1.18.12
[1.18.11]: https://github.com/pironjulien/NexusRelay/compare/v1.18.10...v1.18.11
[1.18.10]: https://github.com/pironjulien/NexusRelay/compare/v1.18.9...v1.18.10
[1.18.9]: https://github.com/pironjulien/NexusRelay/compare/v1.18.8...v1.18.9
[1.18.8]: https://github.com/pironjulien/NexusRelay/compare/v1.18.7...v1.18.8
[1.18.7]: https://github.com/pironjulien/NexusRelay/compare/v1.18.6...v1.18.7
[1.18.6]: https://github.com/pironjulien/NexusRelay/compare/v1.18.5...v1.18.6
[1.18.5]: https://github.com/pironjulien/NexusRelay/compare/v1.18.4...v1.18.5
[1.18.4]: https://github.com/pironjulien/NexusRelay/compare/v1.18.3...v1.18.4
[1.18.3]: https://github.com/pironjulien/NexusRelay/compare/v1.18.2...v1.18.3
[1.18.2]: https://github.com/pironjulien/NexusRelay/compare/v1.18.1...v1.18.2
[1.18.1]: https://github.com/pironjulien/NexusRelay/compare/v1.18.0...v1.18.1
[1.18.0]: https://github.com/pironjulien/NexusRelay/compare/v1.17.0...v1.18.0
[1.17.0]: https://github.com/pironjulien/NexusRelay/compare/v1.16.0...v1.17.0
[1.16.0]: https://github.com/pironjulien/NexusRelay/compare/v1.15.4...v1.16.0
[1.15.4]: https://github.com/pironjulien/NexusRelay/compare/v1.15.3...v1.15.4
[1.15.3]: https://github.com/pironjulien/NexusRelay/compare/v1.15.2...v1.15.3
[1.15.2]: https://github.com/pironjulien/NexusRelay/compare/v1.15.1...v1.15.2
[1.15.1]: https://github.com/pironjulien/NexusRelay/compare/v1.15.0...v1.15.1
[1.15.0]: https://github.com/pironjulien/NexusRelay/compare/v1.14.1...v1.15.0
[1.14.1]: https://github.com/pironjulien/NexusRelay/compare/v1.14.0...v1.14.1
[1.14.0]: https://github.com/pironjulien/NexusRelay/compare/v1.13.11...v1.14.0
[1.13.11]: https://github.com/pironjulien/NexusRelay/compare/v1.13.10...v1.13.11
[1.13.10]: https://github.com/pironjulien/NexusRelay/compare/v1.13.9...v1.13.10
[1.13.9]: https://github.com/pironjulien/NexusRelay/compare/v1.13.8...v1.13.9
[1.13.8]: https://github.com/pironjulien/NexusRelay/compare/v1.13.7...v1.13.8
[1.13.7]: https://github.com/pironjulien/NexusRelay/compare/v1.13.6...v1.13.7
[1.13.6]: https://github.com/pironjulien/NexusRelay/compare/v1.13.5...v1.13.6
[1.13.5]: https://github.com/pironjulien/NexusRelay/compare/v1.13.4...v1.13.5
[1.13.4]: https://github.com/pironjulien/NexusRelay/compare/v1.13.3...v1.13.4
[1.13.3]: https://github.com/pironjulien/NexusRelay/compare/v1.13.2...v1.13.3
[1.13.2]: https://github.com/pironjulien/NexusRelay/compare/v1.13.1...v1.13.2
[1.13.1]: https://github.com/pironjulien/NexusRelay/compare/v1.13.0...v1.13.1
[1.13.0]: https://github.com/pironjulien/NexusRelay/compare/v1.12.12...v1.13.0
[1.12.12]: https://github.com/pironjulien/NexusRelay/compare/v1.12.11...v1.12.12
[1.12.11]: https://github.com/pironjulien/NexusRelay/compare/v1.12.10...v1.12.11
[1.12.10]: https://github.com/pironjulien/NexusRelay/compare/v1.12.9...v1.12.10
[1.12.9]: https://github.com/pironjulien/NexusRelay/compare/v1.12.8...v1.12.9
[1.12.8]: https://github.com/pironjulien/NexusRelay/compare/v1.12.7...v1.12.8
[1.12.7]: https://github.com/pironjulien/NexusRelay/compare/v1.12.6...v1.12.7
[1.12.6]: https://github.com/pironjulien/NexusRelay/compare/v1.12.5...v1.12.6
[1.12.5]: https://github.com/pironjulien/NexusRelay/compare/v1.12.4...v1.12.5
[1.12.4]: https://github.com/pironjulien/NexusRelay/compare/v1.12.3...v1.12.4
[1.12.3]: https://github.com/pironjulien/NexusRelay/compare/v1.12.2...v1.12.3
[1.12.2]: https://github.com/pironjulien/NexusRelay/compare/v1.12.1...v1.12.2
[1.12.1]: https://github.com/pironjulien/NexusRelay/compare/v1.12.0...v1.12.1
[1.12.0]: https://github.com/pironjulien/NexusRelay/compare/v1.11.4...v1.12.0
[1.11.4]: https://github.com/pironjulien/NexusRelay/compare/v1.11.3...v1.11.4
[1.11.3]: https://github.com/pironjulien/NexusRelay/compare/v1.11.1...v1.11.3
[1.11.1]: https://github.com/pironjulien/NexusRelay/compare/v1.11.0...v1.11.1
[1.11.0]: https://github.com/pironjulien/NexusRelay/compare/v1.10.12...v1.11.0
[1.10.12]: https://github.com/pironjulien/NexusRelay/compare/v1.10.11...v1.10.12
[1.10.11]: https://github.com/pironjulien/NexusRelay/compare/v1.10.10...v1.10.11
[1.10.10]: https://github.com/pironjulien/NexusRelay/compare/v1.10.9...v1.10.10
[1.10.9]: https://github.com/pironjulien/NexusRelay/compare/v1.10.8...v1.10.9
[1.10.8]: https://github.com/pironjulien/NexusRelay/compare/v1.10.7...v1.10.8
[1.10.7]: https://github.com/pironjulien/NexusRelay/compare/v1.10.6...v1.10.7
[1.10.6]: https://github.com/pironjulien/NexusRelay/compare/v1.10.5...v1.10.6
[1.10.5]: https://github.com/pironjulien/NexusRelay/compare/v1.10.4...v1.10.5
[1.10.4]: https://github.com/pironjulien/NexusRelay/compare/v1.10.3...v1.10.4
[1.10.3]: https://github.com/pironjulien/NexusRelay/compare/v1.10.2...v1.10.3
[1.10.2]: https://github.com/pironjulien/NexusRelay/compare/v1.10.1...v1.10.2
[1.10.1]: https://github.com/pironjulien/NexusRelay/compare/v1.10.0...v1.10.1
[1.10.0]: https://github.com/pironjulien/NexusRelay/compare/v1.9.0...v1.10.0
[1.9.0]: https://github.com/pironjulien/NexusRelay/compare/v1.8.7...v1.9.0
[1.8.7]: https://github.com/pironjulien/NexusRelay/compare/v1.8.6...v1.8.7
[1.8.6]: https://github.com/pironjulien/NexusRelay/compare/v1.8.5...v1.8.6
[1.8.5]: https://github.com/pironjulien/NexusRelay/compare/v1.8.4...v1.8.5
[1.8.4]: https://github.com/pironjulien/NexusRelay/compare/v1.8.3...v1.8.4
[1.8.3]: https://github.com/pironjulien/NexusRelay/compare/v1.8.2...v1.8.3
[1.8.2]: https://github.com/pironjulien/NexusRelay/compare/v1.8.1...v1.8.2
[1.8.1]: https://github.com/pironjulien/NexusRelay/compare/v1.8.0...v1.8.1
[1.8.0]: https://github.com/pironjulien/NexusRelay/compare/v1.7.0...v1.8.0
[1.7.0]: https://github.com/pironjulien/NexusRelay/compare/v1.6.2...v1.7.0
[1.6.2]: https://github.com/pironjulien/NexusRelay/compare/v1.6.1...v1.6.2
[1.6.1]: https://github.com/pironjulien/NexusRelay/compare/v1.6.0...v1.6.1
[1.6.0]: https://github.com/pironjulien/NexusRelay/compare/v1.5.3...v1.6.0
[1.5.3]: https://github.com/pironjulien/NexusRelay/compare/v1.5.2...v1.5.3
[1.5.2]: https://github.com/pironjulien/NexusRelay/compare/v1.5.1...v1.5.2
[1.5.1]: https://github.com/pironjulien/NexusRelay/compare/v1.5.0...v1.5.1
[1.5.0]: https://github.com/pironjulien/NexusRelay/compare/v1.4.0...v1.5.0
[1.4.0]: https://github.com/pironjulien/NexusRelay/compare/v1.3.2...v1.4.0
[1.3.2]: https://github.com/pironjulien/NexusRelay/compare/v1.3.1...v1.3.2
[1.3.1]: https://github.com/pironjulien/NexusRelay/compare/v1.3.0...v1.3.1
[1.3.0]: https://github.com/pironjulien/NexusRelay/compare/v1.2.0...v1.3.0
[1.2.0]: https://github.com/pironjulien/NexusRelay/compare/v1.1.0...v1.2.0
[1.1.0]: https://github.com/pironjulien/NexusRelay/releases/tag/v1.1.0
