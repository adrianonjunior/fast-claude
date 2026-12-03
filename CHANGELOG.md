# Changelog

## v1.0.1

- Fast Claude now reopens by itself within 10 minutes if it was closed or killed, for example when Windows restarts the shell after updates without running startup apps again. A hidden scheduled task handles this, so no admin is needed, it works on battery, and it never pops the window.
- Copilot key mode renews its keyboard hook after sleep and every 5 minutes, because Windows can silently drop hooks.
- "Quit" from the tray explains that the app comes back, and how to turn that off.
- The log now records start, exit and the reason, to help find problems.
- Uninstaller removes the scheduled task.

## v1.0.0

First public release.

- Global shortcut you can choose, including the Copilot key, with a welcome screen on first run.
- Settings window for the shortcut, language (Portuguese or English) and starting with Windows.
- Answers stream in while they are written. You can choose the model and effort.
- Commands and files through Claude Code tools, plus optional screen control (FastClaudePC MCP server).
- Paste or drag images, a crop tool, and a "Screen" toggle.
- Watch mode with a timeline of what plays on screen, optional Live Captions, and `/notes`.
- `/desktop` hands the conversation to Claude Desktop.
- Saved conversations.
- One-line installer with SHA-256 check, a from-source option, an uninstaller and portable mode.
