import { HttpClient } from '@angular/common/http';
import { Component, OnInit, computed, inject, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { Modal } from '../modal';

interface ConnectInfo {
  inContainer: boolean;
  /** The tracker can write the AI app's settings itself (not when it runs in Docker). */
  canSetup: boolean;
  programPath: string | null;
  programArgs: string[];
  operatingSystem: 'windows' | 'macos' | 'linux';
}

interface SetupResult {
  ok: boolean;
  message: string;
}

interface Step {
  text: string;
  code?: string;
}

interface Agent {
  id: string;
  name: string;
  blurb: string;
  /** The tracker can add itself to this app's settings ("Set it up for me" / JobTracker setup <id>). */
  autoSetup: boolean;
  steps: (ctx: Ctx) => Step[];
  /**
   * For apps that can run commands or edit files themselves: how to add the connector by hand,
   * finishing the sentence "If that doesn't work, ...". Used in the message to paste into the app's chat.
   */
  selfSetup?: (ctx: Ctx) => string;
}

interface Ctx {
  url: string;
  /** How an AI app starts the tracker itself (null when it runs in Docker). */
  stdio: { command: string; args: string[] } | null;
  os: ConnectInfo['operatingSystem'];
}

const AGENT_KEY = 'jobTracker.aiAgent';
const BY_HAND = 'Or by hand: ';

const json = (o: unknown) => JSON.stringify(o, null, 2);

/** stdio for apps that start the program; when it runs in Docker, bridge to the URL instead (needs Node). */
const stdioServer = (c: Ctx) => c.stdio ?? { command: 'npx', args: ['-y', 'mcp-remote', c.url] };

const USE_IT =
  'Then paste a job link or description in its chat. With your resume added (Your profile), it tells you how well the job fits ' +
  'and offers to draft a cover letter, then adds the job to Job Tracker. ' +
  'It can also record news, like "I applied to Acme today" or "Acme rejected me", or summarize your job search.';

export const AGENTS: Agent[] = [
  {
    id: 'claude-desktop',
    name: 'Claude Desktop',
    blurb: 'The Claude app for Windows and Mac. Uses your Claude plan.',
    autoSetup: true,
    steps: (c) => [
      {
        text: 'Or by hand: in Claude Desktop open Settings → Developer → Edit Config. That opens ' +
          (c.os === 'windows' ? '%APPDATA%\\Claude\\claude_desktop_config.json' : '~/Library/Application Support/Claude/claude_desktop_config.json') +
          '. Add this (merge it into "mcpServers" if the file already has one):',
        code: json({ mcpServers: { 'job-tracker': stdioServer(c) } }),
      },
      { text: 'Quit Claude Desktop completely and open it again. ' + USE_IT },
      { text: 'Shortcuts: click + → Add from job-tracker → "Should I apply?", "Add a job", "Draft a cover letter", "Record news about a job" or "Summarize my job search".' },
      ...(c.stdio ? [] : [{ text: 'Because the tracker runs in Docker, this uses Node.js (npx) to connect, and the tracker must be running.' }]),
    ],
  },
  {
    id: 'claude-code',
    name: 'Claude Code',
    blurb: 'Anthropic\'s coding agent in the terminal or your editor. Uses your Claude plan.',
    autoSetup: true,
    steps: (c) => [
      { text: 'Or by hand: run this once in a terminal:', code: `claude mcp add --transport http --scope user job-tracker ${c.url}` },
      { text: 'Keep the tracker running while you use it. ' + USE_IT },
      { text: 'Shortcuts: /mcp__job-tracker__job-fit, /mcp__job-tracker__add-job, /mcp__job-tracker__cover-letter, /mcp__job-tracker__job-update and /mcp__job-tracker__job-summary.' },
    ],
    selfSetup: (c) => `run: claude mcp add --transport http --scope user job-tracker ${c.url}`,
  },
  {
    id: 'cursor',
    name: 'Cursor',
    blurb: 'The Cursor editor\'s agent. Uses your Cursor plan.',
    autoSetup: true,
    steps: (c) => [
      { text: 'Or by hand: open Cursor Settings → MCP → Add new MCP server, or edit ~/.cursor/mcp.json, and add:', code: json({ mcpServers: { 'job-tracker': { url: c.url } } }) },
      { text: 'Keep the tracker running. ' + USE_IT },
    ],
    selfSetup: (c) =>
      `add it to ~/.cursor/mcp.json under "mcpServers" as ${JSON.stringify({ 'job-tracker': { url: c.url } })}, keeping what's already there.`,
  },
  {
    id: 'vscode',
    name: 'VS Code (Copilot)',
    blurb: 'GitHub Copilot Chat in agent mode. Uses your Copilot plan.',
    autoSetup: true,
    steps: (c) => [
      { text: 'Or by hand: run "MCP: Add Server…" from the Command Palette, choose HTTP and enter the address below. Or add this to your user mcp.json:', code: json({ servers: { 'job-tracker': { type: 'http', url: c.url } } }) },
      { text: 'Open Copilot Chat in Agent mode and keep the tracker running. ' + USE_IT },
    ],
    selfSetup: (c) =>
      `add it to my VS Code user mcp.json under "servers" as ${JSON.stringify({ 'job-tracker': { type: 'http', url: c.url } })}, keeping what's already there.`,
  },
  {
    id: 'codex',
    name: 'Codex',
    blurb: 'OpenAI\'s coding agent (CLI and IDE). Uses your ChatGPT plan.',
    autoSetup: true,
    steps: (c) => {
      const s = stdioServer(c);
      const toml = `[mcp_servers.job-tracker]\ncommand = '${s.command}'\nargs = [${s.args.map((a) => `'${a}'`).join(', ')}]`;
      return [
        { text: 'Or by hand: add this to ~/.codex/config.toml:', code: toml },
        { text: 'Start a new Codex session. ' + USE_IT },
      ];
    },
    selfSetup: (c) => {
      const s = stdioServer(c);
      return `add this to ~/.codex/config.toml: [mcp_servers.job-tracker] with command = '${s.command}' and args = [${s.args.map((a) => `'${a}'`).join(', ')}].`;
    },
  },
  {
    id: 'gemini',
    name: 'Gemini CLI',
    blurb: 'Google\'s agent in the terminal.',
    autoSetup: true,
    steps: (c) => [
      { text: 'Or by hand: add this to ~/.gemini/settings.json (merge it into "mcpServers" if the file already has one):', code: json({ mcpServers: { 'job-tracker': { httpUrl: c.url } } }) },
      { text: 'Keep the tracker running. ' + USE_IT },
    ],
    selfSetup: (c) =>
      `add it to ~/.gemini/settings.json under "mcpServers" as ${JSON.stringify({ 'job-tracker': { httpUrl: c.url } })}, keeping what's already there.`,
  },
  {
    id: 'other',
    name: 'Other',
    blurb: 'Any AI app that supports MCP servers.',
    autoSetup: false,
    steps: (c) => [
      { text: 'Add an MCP server named job-tracker. If the app asks for a URL (Streamable HTTP), use:', code: c.url },
      ...(c.stdio ? [{ text: 'If it starts servers as a command (stdio) instead, use:', code: [c.stdio.command, ...c.stdio.args].map((a) => (a.includes(' ') ? `"${a}"` : a)).join(' ') }] : []),
      { text: USE_IT },
    ],
    selfSetup: () => 'add it to your MCP settings (Streamable HTTP, at the address above).',
  },
];

@Component({
  selector: 'app-connect-ai',
  imports: [FormsModule, Modal],
  templateUrl: './connect-ai.html',
  styleUrl: './connect-ai.css',
})
export class ConnectAi implements OnInit {
  private readonly http = inject(HttpClient);

  readonly close = output<void>();

  readonly agents = AGENTS;
  readonly selected = signal(AGENTS.find((a) => a.id === localStorage.getItem(AGENT_KEY)) ?? AGENTS[0]);
  readonly info = signal<ConnectInfo | null>(null);
  readonly copied = signal<string | null>(null);

  readonly settingUp = signal(false);
  readonly setupResult = signal<SetupResult | null>(null);

  readonly ctx = computed<Ctx>(() => {
    const info = this.info();
    return {
      url: `${location.origin}/mcp`,
      stdio: info && !info.inContainer && info.programPath ? { command: info.programPath, args: info.programArgs } : null,
      // The user's own computer (the server may be a Linux container).
      os: /Windows/i.test(navigator.userAgent) ? 'windows' : /Mac/i.test(navigator.userAgent) ? 'macos' : 'linux',
    };
  });

  readonly canSetup = computed(() => !!this.info()?.canSetup && this.selected().autoSetup);

  /** Without the "Set it up for me" button, the by-hand steps are the only way, so drop "Or by hand:". */
  readonly steps = computed(() =>
    this.selected().steps(this.ctx()).map((s) =>
      this.canSetup() || !s.text.startsWith(BY_HAND)
        ? s
        : { ...s, text: s.text[BY_HAND.length].toUpperCase() + s.text.slice(BY_HAND.length + 1) },
    ),
  );
  readonly setupCommand = computed(() => {
    const p = this.info()?.programPath;
    const command = p ? `"${p}" setup ${this.selected().id}` : `JobTracker setup ${this.selected().id}`;
    // The command assumes the default address; on another port, say which one.
    return this.ctx().url === 'http://localhost:5100/mcp' ? command : `${command} --url=${this.ctx().url}`;
  });

  /** A message to paste into an AI app that can run commands or edit files, so it connects itself. */
  readonly askMessage = computed(() => {
    const a = this.selected();
    if (!a.selfSetup) return null;
    const c = this.ctx();
    const lines = [
      `Please connect Job Tracker to yourself as an MCP server named "job-tracker". ` +
        `Job Tracker is running on this computer, and its MCP server is at ${c.url} (Streamable HTTP).`,
    ];
    if (this.canSetup()) {
      lines.push(`The easiest way is to run this command. It adds the server to your settings and backs up the old file first:\n${this.setupCommand()}`);
      lines.push(`If that doesn't work, ${a.selfSetup(c)}`);
    } else {
      lines.push(a.selfSetup(c).replace(/^\w/, (ch) => ch.toUpperCase()));
    }
    lines.push('Then tell me if I need to restart you or start a new session before I can use it.');
    return lines.join('\n\n');
  });

  async ngOnInit(): Promise<void> {
    try {
      this.info.set(await firstValueFrom(this.http.get<ConnectInfo>('/api/ai/connect')));
    } catch {
      /* the HTTP setup still works without it */
    }
  }

  select(a: Agent): void {
    this.selected.set(a);
    this.setupResult.set(null);
    localStorage.setItem(AGENT_KEY, a.id);
  }

  async setUp(): Promise<void> {
    this.settingUp.set(true);
    this.setupResult.set(null);
    try {
      this.setupResult.set(
        await firstValueFrom(this.http.post<SetupResult>(`/api/ai/setup/${this.selected().id}`, {})),
      );
    } catch {
      this.setupResult.set({ ok: false, message: 'The tracker couldn\'t do it. Follow the steps below instead.' });
    } finally {
      this.settingUp.set(false);
    }
  }

  async copy(text: string): Promise<void> {
    try {
      await navigator.clipboard.writeText(text);
      this.copied.set(text);
      setTimeout(() => this.copied.set(null), 1500);
    } catch {
      /* clipboard blocked; the text can still be selected */
    }
  }
}
