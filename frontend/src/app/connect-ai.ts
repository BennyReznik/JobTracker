import { HttpClient } from '@angular/common/http';
import { Component, OnInit, computed, inject, output, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';

interface ConnectInfo {
  inContainer: boolean;
  programPath: string | null;
  operatingSystem: 'windows' | 'macos' | 'linux';
}

interface Step {
  text: string;
  code?: string;
}

interface Agent {
  id: string;
  name: string;
  blurb: string;
  steps: (ctx: Ctx) => Step[];
}

interface Ctx {
  url: string;
  /** The program's path for AI apps that start it themselves (null when running in Docker). */
  exe: string | null;
  os: ConnectInfo['operatingSystem'];
}

const AGENT_KEY = 'jobTracker.aiAgent';

const json = (o: unknown) => JSON.stringify(o, null, 2);

/** stdio for apps that start the program; when it runs in Docker, bridge to the URL instead (needs Node). */
const stdioServer = (c: Ctx) =>
  c.exe ? { command: c.exe, args: ['mcp'] } : { command: 'npx', args: ['-y', 'mcp-remote', c.url] };

const USE_IT =
  'Then paste a job link or description in its chat and ask it to add the job to Job Tracker. ' +
  'It can also record news, like "I applied to Acme today" or "Acme rejected me".';

export const AGENTS: Agent[] = [
  {
    id: 'builtin',
    name: 'Built-in chat',
    blurb: 'Chat right here in the tracker. Needs a Claude API key (billed per use).',
    steps: () => [
      { text: 'Click "Open the assistant" below, then ⚙ to add your Claude API key from console.anthropic.com.' },
      { text: 'Paste a job link or description in the panel. You review each job card and click Save.' },
    ],
  },
  {
    id: 'claude-code',
    name: 'Claude Code',
    blurb: 'Anthropic\'s coding agent in the terminal or your editor. Uses your Claude subscription.',
    steps: (c) => [
      { text: 'Run this once in a terminal:', code: `claude mcp add --transport http --scope user job-tracker ${c.url}` },
      { text: 'Keep the tracker running while you use it. ' + USE_IT },
      { text: 'Shortcut: type /mcp__job-tracker__add-job and paste the posting.' },
    ],
  },
  {
    id: 'claude-desktop',
    name: 'Claude Desktop',
    blurb: 'The Claude app for Windows and Mac. Uses your Claude subscription.',
    steps: (c) => [
      {
        text: 'In Claude Desktop open Settings → Developer → Edit Config. That opens ' +
          (c.os === 'windows' ? '%APPDATA%\\Claude\\claude_desktop_config.json' : '~/Library/Application Support/Claude/claude_desktop_config.json') +
          '. Add this (merge it into "mcpServers" if the file already has one):',
        code: json({ mcpServers: { 'job-tracker': stdioServer(c) } }),
      },
      { text: 'Quit Claude Desktop completely and open it again. ' + USE_IT },
      ...(c.exe ? [] : [{ text: 'Because the tracker runs in Docker, this uses Node.js (npx) to connect, and the tracker must be running.' }]),
    ],
  },
  {
    id: 'cursor',
    name: 'Cursor',
    blurb: 'The Cursor editor\'s agent.',
    steps: (c) => [
      { text: 'Open Cursor Settings → MCP → Add new MCP server, or edit ~/.cursor/mcp.json, and add:', code: json({ mcpServers: { 'job-tracker': { url: c.url } } }) },
      { text: 'Keep the tracker running. ' + USE_IT },
    ],
  },
  {
    id: 'vscode',
    name: 'VS Code (Copilot)',
    blurb: 'GitHub Copilot Chat in agent mode.',
    steps: (c) => [
      { text: 'Run "MCP: Add Server…" from the Command Palette, choose HTTP and enter the address below. Or add this to your user mcp.json:', code: json({ servers: { 'job-tracker': { type: 'http', url: c.url } } }) },
      { text: 'Open Copilot Chat in Agent mode and keep the tracker running. ' + USE_IT },
    ],
  },
  {
    id: 'codex',
    name: 'Codex',
    blurb: 'OpenAI\'s coding agent (CLI and IDE).',
    steps: (c) => {
      const s = stdioServer(c);
      const toml = `[mcp_servers.job-tracker]\ncommand = '${s.command}'\nargs = [${s.args.map((a) => `'${a}'`).join(', ')}]`;
      return [
        { text: 'Add this to ~/.codex/config.toml:', code: toml },
        { text: 'Start a new Codex session. ' + USE_IT },
      ];
    },
  },
  {
    id: 'gemini',
    name: 'Gemini CLI',
    blurb: 'Google\'s agent in the terminal.',
    steps: (c) => [
      { text: 'Add this to ~/.gemini/settings.json (merge it into "mcpServers" if the file already has one):', code: json({ mcpServers: { 'job-tracker': { httpUrl: c.url } } }) },
      { text: 'Keep the tracker running. ' + USE_IT },
    ],
  },
  {
    id: 'other',
    name: 'Other',
    blurb: 'Any AI app that supports MCP servers.',
    steps: (c) => [
      { text: 'Add an MCP server named job-tracker. If the app asks for a URL (Streamable HTTP), use:', code: c.url },
      ...(c.exe ? [{ text: 'If it starts servers as a command (stdio) instead, use:', code: `"${c.exe}" mcp` }] : []),
      { text: USE_IT },
    ],
  },
];

@Component({
  selector: 'app-connect-ai',
  templateUrl: './connect-ai.html',
  styleUrl: './connect-ai.css',
})
export class ConnectAi implements OnInit {
  private readonly http = inject(HttpClient);

  readonly close = output<void>();
  readonly openChat = output<void>();

  readonly agents = AGENTS;
  readonly selected = signal(AGENTS.find((a) => a.id === localStorage.getItem(AGENT_KEY)) ?? AGENTS[0]);
  readonly info = signal<ConnectInfo | null>(null);
  readonly copied = signal<string | null>(null);

  readonly ctx = computed<Ctx>(() => {
    const info = this.info();
    return {
      url: `${location.origin}/mcp`,
      exe: info && !info.inContainer ? info.programPath : null,
      // The user's own computer (the server may be a Linux container).
      os: /Windows/i.test(navigator.userAgent) ? 'windows' : /Mac/i.test(navigator.userAgent) ? 'macos' : 'linux',
    };
  });

  readonly steps = computed(() => this.selected().steps(this.ctx()));

  async ngOnInit(): Promise<void> {
    try {
      this.info.set(await firstValueFrom(this.http.get<ConnectInfo>('/api/ai/connect')));
    } catch {
      /* the HTTP setup still works without it */
    }
  }

  select(a: Agent): void {
    this.selected.set(a);
    localStorage.setItem(AGENT_KEY, a.id);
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
