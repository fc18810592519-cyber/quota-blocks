# Quota Blocks for Windows

A small Codex route mark for the Windows taskbar: quota on the outside,
conversation progress on the inside.

The 30 px mark sits immediately before the notification area. Its outer ring is
the **remaining** Codex weekly quota. The three inner nodes form a quiet route
signal based on the most recently updated local Codex conversation.

Click the mark to open a warm, paper-like work panel:

- up to six recent Codex conversations;
- current milestone, elapsed time, and an explicitly labelled inferred status;
- a scrollable milestone timeline;
- a pin control for keeping the panel open;
- a fixed **回到这个 Codex 对话** action that remains available while the
  timeline scrolls.

> Independent, unofficial project. Not affiliated with, endorsed by, or
> sponsored by OpenAI or Anthropic.

## What it reads

| Purpose | Local source |
| --- | --- |
| **Quota ring** | `codex.exe app-server` over stdio, using the local rate-limit call made by Codex itself. |
| **Conversation list and milestones** | `%USERPROFILE%\.codex\session_index.jsonl` and the corresponding read-only rollout JSONL files under `%USERPROFILE%\.codex\sessions`. |

The milestone reader may display local thread titles and Codex commentary text
inside the panel. It does not modify those files, start a web server, upload
conversation content, or request, collect, or store an API key. Quota access
uses your existing local Codex sign-in. Status labels such as “近期推进·推断” are
deliberately marked as signals: a second local process cannot authoritatively
know whether the Codex desktop UI is still running that turn.

## Requirements

- Windows 10/11
- [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)
  (already present if you have the .NET 8 SDK)
- Codex installed and signed in

## Install

From this `windows/` directory:

```powershell
.\scripts\install.ps1
```

This publishes into `%LOCALAPPDATA%\Programs\QuotaBlocks`, registers launch at
login, and starts the app. Re-run it to update in place.

Build without installing:

```powershell
dotnet build -c Release
```

Check the data path without the UI:

```powershell
.\bin\Release\net8.0-windows\QuotaBlocks.exe --probe
```

Add `--refresh` to also exercise the Claude Code credential refresh:

```powershell
.\bin\Release\net8.0-windows\QuotaBlocks.exe --probe --refresh
```

## Using it

- **Click the route mark** — open or close the conversation panel.
- **Choose a conversation** — show its current milestone and timeline.
- **Scroll the right side** — the timeline moves; the return-to-conversation
  action stays fixed at the bottom.
- **固定 / 已固定** — keep the panel visible while working elsewhere.
- **回到这个 Codex 对话** — open the exact conversation through its local
  `codex://threads/...` link.
- Click elsewhere or press `Esc` to dismiss an unpinned panel.

The route mark follows the taskbar and stays immediately before the notification
area. It disappears with an auto-hidden taskbar and under a fullscreen window.
Quota refreshes every two minutes; milestone signals refresh every ten seconds.

## Implementation notes

Both windows are layered (`UpdateLayeredWindow`) rather than ordinary WinForms
surfaces. That is what lets the bar have no background of its own and still
composite cleanly onto the taskbar, and what gives the panel antialiased rounded
corners over whatever is behind it. A few things that are easy to get wrong and
are worth keeping:

- The bitmap must be **premultiplied** before `UpdateLayeredWindow`; GDI+ hands
  back straight alpha, and the light theme blows out without the conversion.
- `WS_EX_TOPMOST` is applied in `CreateParams`, not via `Form.TopMost` — WinForms
  drops the style again when it re-applies bounds on a layered window.
- The bar uses `WS_EX_NOACTIVATE` so clicking it never steals focus, which means
  the `MouseClick` event does not fire; it overrides `OnMouseDown` instead.
- Because the bar never activates, this process is usually not the foreground
  one, and the panel's `Activate()` is refused — leaving it open with no
  `Deactivate` to dismiss it. `AttachThreadInput` to the current foreground
  thread first makes `SetForegroundWindow` legal. Even so, `Deactivate` is not
  trusted on its own: the panel installs a `WH_MOUSE_LL` hook while it is open
  and closes on any click outside its bounds, whatever the focus situation is.
- That hook runs on the UI thread's message loop, so blocking that thread would
  stall input machine-wide. The quota services `ConfigureAwait(false)` their way
  off it, which matters because the Codex reader waits on a child process as it
  tears down.
- Clicking the taskbar raises `Shell_TrayWnd` within the topmost band and the
  route mark lives inside the taskbar's own rectangle, so it gets covered. A
  `SetWinEventHook(EVENT_SYSTEM_FOREGROUND)` re-asserts topmost immediately.
- Whether to show at all is read from the taskbar window's real position, not
  inferred from the working area — an auto-hidden taskbar slides off-screen and
  never gives the working area back. One test (is enough of the strip on screen
  to sit in?) covers auto-hide, a taskbar moved to another edge, and fullscreen
  windows alike, and the bar positions itself against that same rectangle.
- An `EVENT_OBJECT_LOCATIONCHANGE` hook **scoped to the taskbar's own thread**
  makes that immediate; unscoped it would be every window move on the system. A
  one-second timer re-evaluates as a backstop, which also recovers if explorer
  restarts and takes the hook with it.
- `TrayNotifyWnd` anchors the route mark immediately before the notification
  area instead of assuming that every taskbar starts at the bottom-left.
- All metrics are authored at 96 dpi and scaled by `DeviceDpi / 96`, so the
  widget stays crisp at 150%/200% scaling.

Set `QUOTABLOCKS_LOG=1` to get a `quota-blocks.log` next to the executable.

## Visual identity

The Windows edition uses a custom burnt-orange return mark, warm paper surfaces,
and restrained route signals. The icon files under `assets/` contain no account
data or generated screenshots. OpenAI, ChatGPT, Anthropic, Claude, and Fable are
trademarks of their respective owners.

## License

[MIT](../LICENSE), same as the rest of the repository.
