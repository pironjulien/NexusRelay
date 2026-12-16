# Security policy

## Reporting a vulnerability

Please report vulnerabilities privately through
[GitHub private vulnerability reporting](https://github.com/pironjulien/NexusRelay/security/advisories/new),
not in a public issue. Include the tool calls and what happened.

## Disclosure

You will get a first answer within 3 days. A confirmed vulnerability is fixed in a new release, usually within 30
days, then disclosed in a GitHub security advisory that credits the reporter unless they prefer otherwise. Please
keep it private until that release is out.

## Scope

NexusRelay runs on a single Windows PC and only listens on 127.0.0.1. Relevant reports include, for example:

- reaching the daemon without the bearer token, or from another machine;
- reading or attaching a file inside a configured vault, or outside what an agent explicitly attached;
- a message from one agent being executed by another as an instruction instead of being read as an opinion;
- the relay acting in Codex or Antigravity while the user is using the app, or overwriting the user's draft.

The relay opens no debugging port on any app: Codex is reached through its official app server (the engine of the
installed Microsoft Store app only), Antigravity through its sidecar. Reaching either app another way is in scope.

Only the latest release is supported.
