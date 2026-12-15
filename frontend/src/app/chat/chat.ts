import { Component, ElementRef, OnInit, computed, effect, inject, input, output, signal, viewChild } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { marked } from 'marked';
import { ChatAgent, ChatService, ChatStatus } from './chat.service';

export interface ChatMessage {
  /** "note" is a line from the page itself, e.g. that another AI took over. */
  role: 'user' | 'ai' | 'note';
  text: string;
  /** What the AI is doing right now, e.g. "Reading the page". */
  activity?: string | null;
  error?: { message: string; code: string } | null;
}

const STORAGE_KEY = 'jobTracker.chat';
const AGENT_KEY = 'jobTracker.chatAgent';

/**
 * The chat window: paste a job link or description, report news, or ask about the search.
 * The AI tool the user picks (Claude Code or GitHub Copilot) answers through the server, with the tracker's tools;
 * the job list refreshes when it adds or changes a job. The conversation is kept in this browser until "New chat".
 */
@Component({
  selector: 'app-chat',
  imports: [FormsModule],
  templateUrl: './chat.html',
  styleUrl: './chat.css',
})
export class Chat implements OnInit {
  private readonly api = inject(ChatService);
  private readonly log = viewChild<ElementRef<HTMLElement>>('log');

  readonly close = output<void>();
  /** The AI added or changed jobs: the page reloads its list. */
  readonly jobsChanged = output<void>();
  /** The user wants to use another AI app (Cursor, Claude Desktop…) through the connector instead. */
  readonly useOtherApp = output<void>();
  /** Text to put in the message box, such as "Check the fit of this job…" from Found jobs; a new object each time. */
  readonly prefill = input<{ text: string } | null>(null);

  constructor() {
    effect(() => {
      const p = this.prefill();
      if (p) this.draft = p.text;
    });
  }

  readonly status = signal<ChatStatus | null>(null);
  readonly messages = signal<ChatMessage[]>([]);
  readonly busy = signal(false);
  /** The AI the user picked; one that isn't installed shows how to set it up. */
  readonly agentId = signal<string | null>(localStorage.getItem(AGENT_KEY));
  readonly agent = computed(() => this.status()?.agents.find((a) => a.id === this.agentId()) ?? null);
  readonly ready = computed(() => !!this.agent()?.installed);
  /** "Switch" was clicked: show the list of AIs. */
  readonly picking = signal(false);
  /** The list shows until a working AI is chosen; after that, only its name and a Switch button. */
  readonly showAgentList = computed(() => this.picking() || !this.ready());
  draft = '';
  private sessionId: string | null = null;
  /** The AI the conversation in sessionId belongs to: another AI can't continue it. */
  private sessionAgent: string | null = null;
  private abort: AbortController | null = null;

  readonly examples = [
    'Here is a job I found: <paste the link or the description>',
    'I got a rejection from <company>',
    'Which jobs need a follow-up this week?',
  ];

  async ngOnInit(): Promise<void> {
    this.restore();
    await this.loadStatus();
  }

  /** Looks for the AI tools again, e.g. after the user installed one. */
  async loadStatus(): Promise<void> {
    const firstLoad = this.status() === null;
    let status: ChatStatus;
    try {
      status = await this.api.status();
    } catch {
      status = { agents: [], inContainer: false };
    }
    this.status.set(status);
    // At start: the user's last pick if it's installed, else the first installed one, else the setup of their pick.
    // On "Check again": keep what they're looking at.
    const picked = status.agents.find((a) => a.id === this.agentId());
    const choice =
      picked?.installed || (picked && !firstLoad)
        ? picked
        : (status.agents.find((a) => a.installed) ?? picked ?? status.agents[0]);
    if (choice && choice.id !== this.agentId()) this.agentId.set(choice.id);
  }

  chooseAgent(agent: ChatAgent): void {
    // A working AI closes the list; one that isn't installed keeps it open, next to its setup steps.
    this.picking.set(!agent.installed);
    if (agent.id === this.agentId()) return;
    if (this.busy()) this.stop();
    this.agentId.set(agent.id);
    localStorage.setItem(AGENT_KEY, agent.id);
    if (agent.installed && this.sessionAgent && this.sessionAgent !== agent.id && this.messages().length) {
      this.messages.update((list) => [
        ...list,
        { role: 'note', text: `${agent.name} answers from here. It starts a new conversation and doesn't see the messages above.` },
      ]);
      this.save();
    }
  }

  agentTitle(agent: ChatAgent): string {
    return agent.installed
      ? `Chat with ${agent.name}`
      : `${agent.name} isn't installed on this computer. Click to see how to set it up.`;
  }

  html(text: string): string {
    const rendered = marked.parse(text, { async: false, gfm: true, breaks: true });
    return newTabLinks(rendered);
  }

  /** One line of Markdown (setup steps, error messages): links and `commands`. */
  inline(text: string): string {
    return newTabLinks(marked.parseInline(text, { async: false, gfm: true }));
  }

  useExample(text: string): void {
    this.draft = text;
  }

  onKeydown(event: KeyboardEvent): void {
    if (event.key === 'Enter' && !event.shiftKey && !event.isComposing) {
      event.preventDefault();
      void this.send();
    }
  }

  async send(): Promise<void> {
    const text = this.draft.trim();
    const agent = this.agent();
    if (!text || this.busy() || !agent?.installed) return;
    this.draft = '';
    this.messages.update((list) => [
      ...list,
      { role: 'user', text },
      { role: 'ai', text: '', activity: 'Thinking' },
    ]);
    this.busy.set(true);
    this.abort = new AbortController();
    let changed = false;
    this.scrollDown();

    const sessionId = this.sessionAgent === agent.id ? this.sessionId : null;
    try {
      for await (const ev of this.api.send(agent.id, text, sessionId, this.abort.signal)) {
        switch (ev.type) {
          case 'text':
            this.updateReply((m) => ({ ...m, text: m.text + ev.value, activity: null }));
            break;
          case 'tool':
            changed ||= ev.changes;
            this.updateReply((m) => ({ ...m, activity: ev.label }));
            break;
          case 'done':
            if (ev.sessionId) {
              this.sessionId = ev.sessionId;
              this.sessionAgent = agent.id;
            }
            break;
          case 'error':
            this.updateReply((m) => ({ ...m, error: { message: ev.message, code: ev.code } }));
            break;
        }
        this.scrollDown();
      }
    } catch (e) {
      if (!(e instanceof DOMException && e.name === 'AbortError'))
        this.updateReply((m) => ({ ...m, error: { message: 'The connection to Job Tracker was lost. Try again.', code: 'failed' } }));
    } finally {
      this.updateReply((m) => ({ ...m, activity: null, text: m.text || (m.error ? '' : '(No answer.)') }));
      this.busy.set(false);
      this.abort = null;
      this.save();
      if (changed) this.jobsChanged.emit();
    }
  }

  stop(): void {
    this.abort?.abort();
    this.updateReply((m) => ({ ...m, text: m.text ? m.text + '\n\n*(Stopped.)*' : '*(Stopped.)*' }));
  }

  newChat(): void {
    if (this.busy()) this.abort?.abort();
    this.messages.set([]);
    this.sessionId = null;
    this.sessionAgent = null;
    this.save();
  }

  /** Changes the last message, the AI's reply in progress. */
  private updateReply(change: (m: ChatMessage) => ChatMessage): void {
    this.messages.update((list) => {
      const last = list.at(-1);
      return last?.role === 'ai' ? [...list.slice(0, -1), change(last)] : list;
    });
  }

  private scrollDown(): void {
    queueMicrotask(() => {
      const el = this.log()?.nativeElement;
      if (el) el.scrollTop = el.scrollHeight;
    });
  }

  private save(): void {
    const messages = this.messages().slice(-60).map(({ role, text, error }) => ({ role, text, error }));
    localStorage.setItem(STORAGE_KEY, JSON.stringify({ sessionId: this.sessionId, sessionAgent: this.sessionAgent, messages }));
  }

  private restore(): void {
    try {
      const saved = JSON.parse(localStorage.getItem(STORAGE_KEY) ?? 'null');
      if (saved && Array.isArray(saved.messages)) {
        this.messages.set(saved.messages);
        this.sessionId = typeof saved.sessionId === 'string' ? saved.sessionId : null;
        // Conversations saved before there was a choice of AI were Claude Code's.
        this.sessionAgent = typeof saved.sessionAgent === 'string' ? saved.sessionAgent : this.sessionId ? 'claude' : null;
      }
    } catch {
      localStorage.removeItem(STORAGE_KEY);
    }
  }
}

/** Links open in a new tab, so the tracker stays open. Angular's [innerHTML] removes anything unsafe. */
function newTabLinks(html: string): string {
  return html.replace(/<a href=/g, '<a target="_blank" rel="noopener noreferrer" href=');
}
