# Privacy

Quota Blocks runs locally on your Mac or Windows PC. It does not operate a
server, collect analytics, show ads, or send telemetry.

## Windows

The Windows edition does not request, collect, or store an API key. It uses your
existing local Codex sign-in and:

- starts the locally installed Codex app server over stdio and requests local
  rate-limit data;
- reads `%USERPROFILE%\.codex\session_index.jsonl` and matching rollout JSONL
  files under `%USERPROFILE%\.codex\sessions` in read-only mode;
- displays selected local thread titles and Codex commentary milestones only in
  the on-device panel;
- opens a selected conversation through a local `codex://threads/...` link.

Conversation content, thread identifiers, rollout paths, and quota values are
not uploaded, added to the repository, or sent to a third-party service. The app
does not write to Codex session files.

## macOS

The macOS edition reads the locally installed ChatGPT/Codex rate-limit source
and an existing Claude Code OAuth credential. It sends the Claude access token
only to Anthropic's official usage endpoint at `api.anthropic.com`.

Claude Code credentials are read-only: Quota Blocks does not refresh, rotate,
or write them. Credentials are never written into the app bundle, repository,
logs, or a third-party service. Quota values are kept only in memory.

Opening a provider's usage page from the macOS menu launches that website in
your default browser, where the provider's own privacy policy applies.
