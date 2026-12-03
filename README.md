# xRepoNotes

**xRepoNotes is a dark-themed Markdown sticky-notes and repository notebook suite for Windows, Android, and xServer that keeps project ideas, checklists, and technical notes tied directly to your Git repositories.**

Instead of losing project notes across scattered text files or generic cloud apps, xRepoNotes automatically discovers your local Git repositories, organizes notes into sticky cards or a split-pane Markdown editor, cleans up rough drafts with one-click AI formatting, and syncs across Windows and Android via your own xServer API while keeping a separate local-only Work Notebook completely offline.

---

## Why xRepoNotes?

- **General note apps aren't aware of your Git projects** — you end up searching through flat folders trying to remember which repo a snippet or task belonged to.
- **Raw scratch notes quickly turn messy** — cleaning up rough thoughts into readable headings, checklists, and code blocks slows you down.
- **Mixing work and personal notes in one cloud sync is risky** — sensitive work notes shouldn't leak onto personal sync servers.
- **xRepoNotes keeps every note organized, fast, and under your control** — linking personal notes to real Git repos across Windows and Android while isolating Work Notebook data strictly on-device.

---

## Key Features

- **Automatic Git Repository Discovery** — Scans your configured root code directory in the background for `.git` directories, worktrees, and submodules without freezing the UI, and preserves notes with a `(not found)` marker if a repo moves.
- **Dual Views: Sticky Dashboard & Split-Pane Editor** — Edit notes inline on color-coded repository sticky cards, or expand into a full-screen monospace Markdown editor with a live rendered preview (`Esc` to return).
- **Personal Sync & Isolated Work Notebook** — Sync your Personal Notebook across Windows and Android through the central xServer HTTP API, and switch to the Work Notebook for a strictly local-only SQLite database (`work_notebook.db`) that never syncs.
- **One-Click AI Markdown Formatter** — Turns messy drafts into clean Markdown headings, bullet lists, and fenced code blocks using your own local AI server (such as `http://xserver.local:11435/v1` or Ollama) or an optional Google Gemini key — with live cancel and one-click **Undo AI**.
- **Zero-Flash Pure Dark Theme & Native Android Client** — Uses DWM cloaking and native dark captions on Windows so the app never flashes white on launch, paired with a native Android client featuring Notes, File Editor, and Settings.

---

## How It Works

1. **Point to Your Repos Folder** — Open Settings and choose the parent directory holding your Git repositories; xRepoNotes automatically populates the sidebar with detected projects.
2. **Capture & Organize Notes** — Press `Ctrl+N` to create a sticky note tagged to the active repository (or General), edit inline, or expand into the split-pane Markdown preview.
3. **Clean Up with AI (Optional)** — Click **✦ Format** to structure rough notes into clean Markdown via your configured local or cloud AI endpoint, and revert anytime with **Undo AI**.
4. **Sync Safely Across Devices** — Connect Windows and Android clients to your self-hosted xServer Notes API (`port 11436`) for Personal Notebook sync while keeping Work Notebook data 100% local.

---

## Privacy & Security

- **Isolated Local-Only Work Notebook** — Work notes live in a separate `%LOCALAPPDATA%\RepoNotes\work_notebook.db` file and are never sent to xServer or any external service.
- **Encrypted Credential Storage** — API keys are encrypted at rest with Windows DPAPI (`DataProtectionScope.CurrentUser`) on desktop and Android Keystore on mobile.
- **Self-Hosted Sync & Zero Hardcoded Endpoints** — All Notes API URLs, AI endpoints, and keys are user-configured; clients talk to your xServer over HTTP with an `X-RepoNotes-Key` header rather than exposing raw SQLite files.
- **Durable SQLite Storage & Daily Backups** — Uses SQLite WAL mode with 500ms debounced auto-save and server-side daily online backups with integrity verification and 14-day retention.

---

## How It Compares

| Capability | Typical Note Apps | xRepoNotes |
|---|---|---|
| **Git Repository Awareness** | Manual folders or tags only | Automatic `.git` discovery & per-repo sticky cards |
| **Work / Personal Separation** | All notes synced to one cloud account | Synced Personal Notebook + strictly offline Work Notebook |
| **AI Formatting** | Paid cloud subscriptions | Local Ollama / xServer gateway or optional Gemini + Undo |
| **Ownership & Hosting** | Proprietary vendor cloud | Self-hosted xServer SQLite API + native Windows & Android |

---

## Central xServer Database API & Android Client

- **Central API (`Server/`)**: Owns the shared SQLite database on xServer (`port 11436`, authenticated with `X-RepoNotes-Key`). Windows keeps a local cache at `%LOCALAPPDATA%\RepoNotes\notes.db`, migrates existing notes on first connection, and refreshes while idle. See [Server/README.md](Server/README.md) for deployment and authentication instructions.
- **Native Android App (`android/`)**: Provides Notes, File Editor, and Settings drawer destinations, connects to the central API, encrypts keys via Android Keystore, and registers file-open/share intents. Open `android/` in Android Studio or run `.\android\.build.ps1`.

## Prerequisites

- **Operating System**: Windows 10 (1809+) or Windows 11
- **Runtime / SDK**: [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (or runtime)

## Quick Start & Building

### Using the Build Script (`.build.ps1`)

```powershell
# Build in Release mode (default)
.\.build.ps1

# Build and launch immediately
.\.build.ps1 -Run

# Clean previous build artifacts and compile in Debug mode
.\.build.ps1 -Clean -Configuration Debug

# Publish self-contained distribution package to .\publish
.\.build.ps1 -Publish
```

### Using the .NET CLI

```powershell
dotnet build -c Release
dotnet run -c Release
dotnet publish -c Release -o ./publish
```

## Configuration & Usage

1. **Set your Repos Directory** — Open **Settings** (gear icon), click **Browse…**, select the parent folder containing your Git repositories, and click **Save**.
2. **Configure AI Note Formatting** — Open **Settings**:
   - **Shared xServer / local OpenAI-compatible gateway**: Set **AI Server URL** to `http://<your-server-ip>:11435/v1` (or your local HTTPS URL), click **Fetch models**, and select your preferred model/profile.
   - **Cloud AI (Google Gemini)**: Leave **AI Server URL** blank, enter your model name (e.g., `gemini-2.5-flash`), and provide your Gemini API key.
3. **Keyboard Shortcuts**:
   - `Ctrl+N` — Create a new note
   - `Ctrl+F` — Focus the search bar
   - `Esc` — Close the expanded editor and return to the dashboard

## Project Structure

```text
xRepoNotes/
├── android/                  # Native Android client
├── Server/                   # Central xServer API and SQLite backup service
├── .build.ps1                # PowerShell build, run, and publish script
├── xRepoNotes.csproj         # .NET 10 WPF project definition
├── App.xaml / App.xaml.cs    # Entry point, DB initialization, error handling
├── MainWindow.xaml (.cs)     # Sticky dashboard, search/filter, and split-pane editor
├── SettingsWindow.xaml (.cs) # Repo directory, Notes API, and AI endpoint settings
├── Theme.xaml                # Complete dark palette and control templates
├── DarkDialog.cs             # Themed modal dialogs
├── Models/                   # NoteVM, RepoColors, SidebarEntry, RepoChoice
└── Services/                 # AiFormatter, Database, MarkdownRenderer, Native, RepoScanner
```

## License

Licensed under the **GNU General Public License v3.0 (GPL-3.0)**. See [LICENSE](LICENSE) for details.
