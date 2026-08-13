<p align="center">
  <img src="windows/assets/codex-quota-launcher.png" width="96" alt="Quota Blocks route mark">
</p>

# Quota Blocks

**A calmer way to keep Codex visible without keeping Codex in the foreground.**

Quota Blocks began as a compact quota meter and now has two platform-specific
expressions:

| Platform | What you see | Source and installation |
| --- | --- | --- |
| **Windows 10/11** | A 30 px Codex route mark beside the notification area. Its ring shows weekly quota; click it for recent local conversations and milestones. | [windows/](windows/) |
| **macOS 14+** | Two compact menu-bar rows for ChatGPT/Codex and Claude quota. | [mac/](mac/) |

The Windows edition is intentionally personal and quiet: warm paper surfaces,
one burnt-orange route mark, honest inferred status labels, and a fixed action
that always takes you back to the selected Codex conversation.

> Quota Blocks is an independent, unofficial open-source project. It is not
> affiliated with, endorsed by, or sponsored by OpenAI or Anthropic.

## Privacy

Quota Blocks has no server, analytics, ads, or telemetry. The Windows edition
does not request, collect, or store an API key; it uses your existing local
Codex sign-in to read quota and reads conversation milestones from local Codex
data. Both stay on the machine, and conversation content is never uploaded.
Platform details are documented in [PRIVACY.md](PRIVACY.md).

## License

[MIT](LICENSE) · Copyright © 2026 Nathan Cheng Yi
