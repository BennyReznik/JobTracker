import { HttpErrorResponse } from '@angular/common/http';
import { Component, ElementRef, OnInit, inject, output, signal, viewChild } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { AiSettings, ChatDraft, Job, STATUSES } from './job.model';
import { JobService } from './job.service';

interface ChatItem {
  from: 'user' | 'assistant' | 'error';
  text: string;
  drafts: DraftItem[];
  usage?: string;
}

interface DraftItem extends ChatDraft {
  state: 'open' | 'saved' | 'dismissed' | 'editing';
}

export const MODELS = [
  { value: 'claude-opus-5-5', label: 'Claude Opus 5.5 (best results)' },
  { value: 'claude-sonnet-5-5', label: 'Claude Sonnet 5.5 (cheaper)' },
  { value: 'claude-haiku-5-5', label: 'Claude Haiku 5.5 (cheapest)' },
];

const FIELD_LABELS: Record<string, string> = {
  company: 'Company', role: 'Role', status: 'Status', applied: 'Applied', nextStep: 'Next step',
  nextDate: 'Next date', url: 'Link', notes: 'Notes', location: 'Location', carMin: 'Car min',
  carMax: 'Car max', carNote: 'Car note', transitMin: 'Transit min', transitMax: 'Transit max',
  transitNote: 'Transit note',
};

@Component({
  selector: 'app-assistant',
  imports: [FormsModule],
  templateUrl: './assistant.html',
  styleUrl: './assistant.css',
})
export class Assistant implements OnInit {
  private readonly api = inject(JobService);

  /** A draft was saved: the page adds or replaces the job in its list. */
  readonly saved = output<Job>();
  /** The user wants to edit a draft in the normal job dialog first. */
  readonly edit = output<ChatDraft>();
  readonly close = output<void>();
  /** Open the "Connect your AI" screen. */
  readonly connect = output<void>();

  readonly models = MODELS;
  readonly settings = signal<AiSettings | null>(null);
  readonly showSettings = signal(false);
  readonly items = signal<ChatItem[]>([]);
  readonly busy = signal(false);
  readonly settingsError = signal<string | null>(null);

  private conversationId: string | null = null;
  message = '';

  // Settings form
  keyInput = '';
  modelInput = MODELS[0].value;
  profileInput = '';

  private readonly scroller = viewChild<ElementRef<HTMLElement>>('scroller');

  async ngOnInit(): Promise<void> {
    try {
      const s = await this.api.getAiSettings();
      this.applySettings(s);
      this.showSettings.set(!s.hasKey);
    } catch {
      this.settingsError.set('Could not load the assistant settings.');
    }
  }

  private applySettings(s: AiSettings): void {
    this.settings.set(s);
    this.modelInput = s.model;
    this.profileInput = s.profile;
    this.keyInput = '';
  }

  isKnownModel(m: string): boolean {
    return MODELS.some((x) => x.value === m);
  }

  // ---- settings ----

  async saveSettings(): Promise<void> {
    this.settingsError.set(null);
    try {
      const s = await this.api.saveAiSettings({
        apiKey: this.keyInput.trim() ? this.keyInput.trim() : null,
        model: this.modelInput,
        profile: this.profileInput,
      });
      this.applySettings(s);
      if (s.hasKey) this.showSettings.set(false);
      else this.settingsError.set('Add an API key to use the assistant.');
    } catch {
      this.settingsError.set('Saving the settings failed.');
    }
  }

  async removeKey(): Promise<void> {
    if (!confirm('Remove the saved API key from this computer?')) return;
    const s = await this.api.saveAiSettings({ apiKey: '', model: null, profile: null });
    this.applySettings(s);
  }

  // ---- chat ----

  onKey(e: KeyboardEvent): void {
    if (e.key === 'Enter' && !e.shiftKey && !e.isComposing) {
      e.preventDefault();
      void this.send();
    }
  }

  async send(): Promise<void> {
    const text = this.message.trim();
    if (!text || this.busy()) return;
    this.message = '';
    this.push({ from: 'user', text, drafts: [] });
    this.busy.set(true);
    try {
      const r = await this.api.chat(this.conversationId, text);
      this.conversationId = r.conversationId;
      this.push({
        from: 'assistant',
        text: r.reply,
        drafts: r.drafts.map((d) => ({ ...d, state: 'open' as const })),
        usage: `${r.usage.model} · ${r.usage.inputTokens.toLocaleString()} tokens in, ${r.usage.outputTokens.toLocaleString()} out`,
      });
    } catch (e) {
      const detail = e instanceof HttpErrorResponse ? e.error?.detail : null;
      this.push({ from: 'error', text: detail ?? 'The assistant could not answer. Is the app still running?', drafts: [] });
    } finally {
      this.busy.set(false);
    }
  }

  async newChat(): Promise<void> {
    if (this.conversationId) {
      try { await this.api.forgetChat(this.conversationId); } catch { /* it's only memory */ }
    }
    this.conversationId = null;
    this.items.set([]);
  }

  private push(item: ChatItem): void {
    this.items.update((list) => [...list, item]);
    setTimeout(() => {
      const el = this.scroller()?.nativeElement;
      if (el) el.scrollTop = el.scrollHeight;
    });
  }

  // ---- drafts ----

  statusLabel(s: string): string {
    return STATUSES.find((x) => x.value === s)?.label ?? s;
  }

  changedText(d: ChatDraft): { label: string; value: string }[] {
    const job = d.job as unknown as Record<string, unknown>;
    return d.changed.map((key) => ({
      label: FIELD_LABELS[key] ?? key,
      value: key === 'status' ? this.statusLabel(String(job[key])) : job[key] == null ? '(empty)' : String(job[key]),
    }));
  }

  commute(min: number | null, max: number | null): string | null {
    if (min == null && max == null) return null;
    return min == null || max == null || min === max ? `${min ?? max} min` : `${min}–${max} min`;
  }

  async saveDraft(d: DraftItem): Promise<void> {
    try {
      const job = d.kind === 'update' && d.jobId
        ? await this.api.update(d.jobId, d.job)
        : await this.api.create(d.job);
      this.setDraftState(d, 'saved');
      this.saved.emit(job);
    } catch {
      this.push({ from: 'error', text: 'Saving failed. Try "Edit first" to check the fields.', drafts: [] });
    }
  }

  editDraft(d: DraftItem): void {
    this.setDraftState(d, 'editing');
    this.edit.emit(d);
  }

  dismissDraft(d: DraftItem): void {
    this.setDraftState(d, 'dismissed');
  }

  private setDraftState(d: DraftItem, state: DraftItem['state']): void {
    this.items.update((list) =>
      list.map((item) => ({
        ...item,
        drafts: item.drafts.map((x) => (x.draftId === d.draftId ? { ...x, state } : x)),
      })),
    );
  }
}
