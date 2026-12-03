<p align="center"><img src="assets/icon.png" width="72" alt=""></p>

<h1 align="center">Fast Claude</h1>

<p align="center">
A tiny, light window for Windows that opens with one shortcut and answers right away using <a href="https://docs.claude.com/en/docs/claude-code/overview">Claude Code</a>.<br>
Ask anything, paste screenshots, let it run commands or use your screen, and follow along with videos and meetings.
</p>

<p align="center">
<a href="#english">English</a> · <a href="#português">Português</a>
</p>

> **Unofficial project.** Fast Claude is not made by, affiliated with or endorsed by Anthropic. "Claude" is a trademark of Anthropic. It uses your own Claude Code installation and account.

---

## English

### Features

- **One shortcut, anywhere.** Pick any key combination (default `Ctrl+Alt+Space`), or the **Copilot key** on new keyboards. Press it again or `Esc` to hide.
- **Fast answers.** Streams the reply as it is written. Choose the model (Haiku, Sonnet, Opus, Fable) and reasoning effort from the window.
- **Acts on your PC.** It prefers commands (PowerShell, files, web search) because they are fast and invisible. It uses screen control (screenshot, click, type) only when needed. It asks before anything irreversible and never types passwords.
- **Images.** Paste with `Ctrl+V`, drag files in, or click the crop icon to grab part of the screen. The **Screen** toggle sends your current screen with each question.
- **Watch mode** (eye icon or `/watch`). It follows what plays on your screen (video, class, meeting, slides) and keeps a timeline in the background. You can ask questions at any time, and `/notes` turns the log into notes (summary, key points, decisions, action items). If Windows **Live Captions** is open, what is said is used too.
- **`/desktop`** moves the conversation into Claude Desktop to keep going there.
- **Saved conversations.** Each press of the shortcut starts a new conversation, and the old ones are under **Recent**.
- **Portuguese and English** interface, which follows Windows unless you pick one.

### Requirements

- Windows 10 or 11.
- [Claude Code](https://docs.claude.com/en/docs/claude-code/setup), installed and signed in:
  ```powershell
  irm https://claude.ai/install.ps1 | iex
  claude   # run once to sign in, then close it
  ```
  It uses your Claude subscription or API account, like the `claude` command does.

### Install

Run this in PowerShell (no admin needed):

```powershell
irm https://raw.githubusercontent.com/adrianonjunior/fast-claude/main/install.ps1 | iex
```

The installer:
- downloads the latest release and checks its SHA-256;
- installs it to `%LOCALAPPDATA%\FastClaude`;
- adds Start menu shortcuts and starts it with Windows (a hidden task also reopens it within 10 minutes if it was closed);
- opens Fast Claude so you can pick your shortcut.

Other ways:

- **Zip.** Download `FastClaude-x.y.z.zip` from [Releases](https://github.com/adrianonjunior/fast-claude/releases), extract it and run:
  ```powershell
  powershell -ExecutionPolicy Bypass -File .\install.ps1
  ```
- **Build on your own PC from source.** This uses the C# compiler that ships with Windows, so nothing else is needed:
  ```powershell
  & ([scriptblock]::Create((irm https://raw.githubusercontent.com/adrianonjunior/fast-claude/main/install.ps1))) -FromSource
  ```
- **Set the shortcut during install:**
  ```powershell
  & ([scriptblock]::Create((irm https://raw.githubusercontent.com/adrianonjunior/fast-claude/main/install.ps1))) -Hotkey "Ctrl+Shift+K"
  ```

Installer options:

| Option | What it does |
|---|---|
| `-Hotkey "Ctrl+Alt+Space"` | Sets the shortcut and skips the welcome window. Use `Copilot` for the Copilot key. |
| `-FromSource` | Compiles on your PC instead of downloading the prebuilt exes. |
| `-Version v1.0.0` | Installs a specific release. |
| `-NoStartup` | Doesn't start with Windows. |
| `-NoClaudeIcon` | Keeps Fast Claude's own icon. By default, it uses the Claude Desktop icon if Claude Desktop is installed. |

### Usage

| | |
|---|---|
| Your shortcut | Opens a new conversation. Press it again to hide. While Claude is using the screen, it stops it. |
| `Enter` | Send |
| `Esc` | Hide |
| `Ctrl+N` | New conversation |
| `Ctrl+V` / drag | Attach images (up to 6) |
| `Ctrl+Backspace` | Delete a word |
| `/` | Shows the commands |

Commands: `/desktop`, `/watch`, `/notes`, `/new`, `/settings`, `/help`. The Portuguese names work too.

### Changing the shortcut

Use the **tray icon → Settings**, type `/settings` in the window, or open the **Fast Claude Settings** shortcut in the Start menu. Click the box and press the new combination. Settings warns you if Windows or another app already uses it.

**Copilot key.** Click **Use the Copilot key**. Windows reserves that key (it sends `Win+Shift+F23`), so Fast Claude catches it with a keyboard hook, the same way PowerToys does. If you already remapped the key in PowerToys, set Fast Claude to the shortcut you mapped it to instead.

### Files

| What | Where |
|---|---|
| Program, settings (`config.txt`), conversations, watch logs | `%LOCALAPPDATA%\FastClaude` |
| Notes from `/notes` | `Documents\Fast Claude\Notes` (change with `notes_dir=` in `config.txt`) |

`config.txt` keys:
- `hotkey`
- `lang` (`auto` / `pt` / `en`)
- `model`
- `effort`
- `screen`
- `notes_dir`
- `claude_path`: a custom path to `claude.exe`

**Portable mode.** Put an empty file named `portable` next to `FastClaude.exe`, and all data stays in that folder.

### Uninstall

```powershell
& "$env:LOCALAPPDATA\FastClaude\uninstall.ps1"            # removes everything
& "$env:LOCALAPPDATA\FastClaude\uninstall.ps1" -KeepData  # keeps conversations and settings
```

### Privacy and safety

- Fast Claude has no server. It only starts your local `claude` command, which talks to Anthropic the same way Claude Code does.
- Screenshots are sent only when you ask: the Screen toggle, the crop tool, Watch mode, or when Claude uses screen control for a task you gave it. The Fast Claude window is hidden from screenshots.
- Claude can run commands on your PC. The built-in instructions tell it to ask before deleting, installing, sending, buying or changing settings, and never to type passwords. It is still an AI, so read what it is about to do.
- The executables are not code-signed, so Windows SmartScreen or your antivirus may warn about them. If you prefer, build them yourself with `-FromSource` or `build.ps1`.

### Build

```powershell
git clone https://github.com/adrianonjunior/fast-claude.git
cd fast-claude
.\build.ps1            # dist\FastClaude.exe + dist\FastClaudePC.exe
.\build.ps1 -Package   # also the release zip + .sha256
```

You need only Windows, because `csc.exe` from .NET Framework 4 is built in. The code is in `src/`:
- `FastClaude.cs` is the app.
- `FastClaudePC.cs` is the small MCP server that gives Claude screenshot, click and type.

### Troubleshooting

- **The shortcut does nothing.** Another app may use it, so pick another in Settings. Check that Fast Claude is running: its icon should be in the tray. If it was closed, it comes back within 10 minutes, or you can open it from the Start menu.
- **Install from a terminal inside a packaged app.** The Claude Desktop terminal is one example: Windows may redirect `%LOCALAPPDATA%` and the registry into that app's private storage, so Fast Claude won't start with Windows. Run the installer from a normal PowerShell window instead.
- **"Claude Code was not found"**. Install it (see Requirements), or set `claude_path=` in `config.txt`.
- **"ended without an answer"**. Run `claude` in a terminal to check that you are signed in and online.
- **Copilot key opens Copilot / Start.** Choose "Use the Copilot key" in Settings again. If PowerToys remaps the key, use the remapped shortcut instead.
- A log is kept in `%LOCALAPPDATA%\FastClaude\log.txt`.

### License

[MIT](LICENSE)

---

## Português

Uma janelinha leve para Windows que abre com um atalho e responde na hora usando o [Claude Code](https://docs.claude.com/pt/docs/claude-code/overview). Você pode perguntar qualquer coisa, colar prints, deixar que ele rode comandos ou mexa na tela, e pedir que acompanhe vídeos e reuniões com você.

> **Projeto não oficial**, sem vínculo com a Anthropic. Usa o seu próprio Claude Code e a sua conta.

### Recursos

- **Um atalho, em qualquer lugar.** Escolha a combinação que quiser (padrão `Ctrl+Alt+Space`) ou a **tecla Copilot**. Aperte de novo ou `Esc` para esconder.
- **Resposta rápida**, que aparece enquanto é escrita. Você escolhe o modelo e o esforço de raciocínio na própria janela.
- **Age no seu PC.** Prefere comandos (PowerShell, arquivos, pesquisa na web) e só usa o controle da tela quando precisa. Pede confirmação antes de algo irreversível e nunca digita senhas.
- **Imagens.** `Ctrl+V`, arrastar, ou o ícone de recorte para pegar um pedaço da tela. O botão **Tela** manda a tela junto com a pergunta.
- **Modo acompanhar** (ícone do olho ou `/acompanhar`). Segue o que passa na tela (vídeo, aula, reunião) e monta uma linha do tempo. Você pergunta a qualquer momento, e `/notas` vira notas organizadas. Se as **Legendas ao Vivo** do Windows estiverem abertas, o que é falado entra também.
- **`/desktop`** leva a conversa para o Claude Desktop.
- **Conversas salvas** em **Recentes**.
- Interface em **português e inglês**.

### Instalar

1. Instale o Claude Code e entre na conta, só uma vez:
   ```powershell
   irm https://claude.ai/install.ps1 | iex
   claude
   ```
2. Instale o Fast Claude:
   ```powershell
   irm https://raw.githubusercontent.com/adrianonjunior/fast-claude/main/install.ps1 | iex
   ```
3. Na janela que abrir, escolha o seu atalho. Pronto.

Também dá para baixar o zip em [Releases](https://github.com/adrianonjunior/fast-claude/releases) e rodar o `install.ps1`, ou compilar no seu PC com `-FromSource` (veja as opções na tabela em inglês acima).

### Uso

- O seu atalho abre uma conversa nova. `Enter` envia, `Esc` esconde, `Ctrl+N` começa uma conversa nova e `Ctrl+Backspace` apaga uma palavra.
- Comandos: `/desktop`, `/acompanhar`, `/notas`, `/nova`, `/config`, `/ajuda`.
- **Mudar o atalho:** ícone na bandeja → Configurações, ou `/config`, ou o atalho "Fast Claude Settings" no menu Iniciar. Clique na caixa e aperte a combinação nova.
- **Tecla Copilot:** em Configurações, "Usar a tecla Copilot". Se você já remapeou a tecla no PowerToys, use no Fast Claude o atalho para o qual ela foi mapeada.

### Arquivos

- O programa, as configurações e as conversas ficam em `%LOCALAPPDATA%\FastClaude`.
- As notas ficam em `Documentos\Fast Claude\Notas`.

### Desinstalar

```powershell
& "$env:LOCALAPPDATA\FastClaude\uninstall.ps1"
```

Use `-KeepData` para manter as conversas e as configurações.

### Privacidade

Não há servidor próprio: o Fast Claude só chama o `claude` instalado no seu PC. A tela só é enviada quando você pede. Os executáveis não são assinados, então o Windows ou o antivírus podem avisar. Se preferir, compile você mesmo com `-FromSource`.
