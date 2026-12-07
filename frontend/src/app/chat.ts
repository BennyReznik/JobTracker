import { Component, ElementRef, OnInit, inject, output, signal, viewChild } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { marked } from 'marked';
import { ChatService, ChatStatus } from './chat.service';

export interface ChatMessage {
  role: 'user' | 'ai';
  text: string;
  /** What the AI is doing right now, e.g. "Reading the page". */
  activity?: string | null;
  error?: { message: string; code: string } | null;
}

const STORAGE_KEY = 'jobTracker.chat';

/**
 * The chat window: paste a job link or description, report news, or ask about the search.
 * Your own Claude Code answers through the server, with the tracker's tools; the job list refreshes
 * when it adds or changes a job. The conversation is kept in this browser until "New chat".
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
  /** The user wants to use another AI app (Copilot, Cursor, Claude Desktop…) through the connector instead. */
  readonly useOtherApp = output<void>();

  readonly status = signal<ChatStatus | null>(null);
  readonly messages = signal<ChatMessage[]>([]);
  readonly busy = signal(false);
  draft = '';
  private sessionId: string | null = null;
  private abort: AbortController | null = null;

  readonly examples = [
    'Here is a job I found: <paste the link or the description>',
    'I got a rejection from <company>',
    'Which jobs need a follow-up this week?',
  ];

  async ngOnInit(): Promise<void> {
    this.restore();
    try {
      this.status.set(await this.api.status());
    } catch {
      this.status.set({ available: false, inContainer: false });
    }
  }

  html(text: string): string {
    const rendered = marked.parse(text, { async: false, gfm: true, breaks: true });
    // Links open in a new tab, so the tracker stays open. Angular's [innerHTML] removes anything unsafe.
    return rendered.replace(/<a href=/g, '<a target="_blank" rel="noopener noreferrer" href=');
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
    if (!text || this.busy()) return;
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

    try {
      for await (const ev of this.api.send(text, this.sessionId, this.abort.signal)) {
        switch (ev.type) {
          case 'text':
            this.updateReply((m) => ({ ...m, text: m.text + ev.value, activity: null }));
            break;
          case 'tool':
            changed ||= ev.changes;
            this.updateReply((m) => ({ ...m, activity: ev.label }));
            break;
          case 'done':
            this.sessionId = ev.sessionId ?? this.sessionId;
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
    localStorage.setItem(STORAGE_KEY, JSON.stringify({ sessionId: this.sessionId, messages }));
  }

  private restore(): void {
    try {
      const saved = JSON.parse(localStorage.getItem(STORAGE_KEY) ?? 'null');
      if (saved && Array.isArray(saved.messages)) {
        this.messages.set(saved.messages);
        this.sessionId = typeof saved.sessionId === 'string' ? saved.sessionId : null;
      }
    } catch {
      localStorage.removeItem(STORAGE_KEY);
    }
  }
}
