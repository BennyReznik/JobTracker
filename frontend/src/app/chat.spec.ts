import { TestBed } from '@angular/core/testing';
import { Chat } from './chat';
import { ChatEvent, ChatService, readEvents } from './chat.service';

describe('Chat', () => {
  let api: { status: ReturnType<typeof vi.fn>; send: ReturnType<typeof vi.fn> };

  /** Makes the next reply consist of these events. */
  function reply(...events: ChatEvent[]): void {
    api.send.mockImplementationOnce(async function* () {
      yield* events;
    });
  }

  async function open(available = true): Promise<Chat> {
    api = { status: vi.fn(async () => ({ available, inContainer: false })), send: vi.fn() };
    TestBed.configureTestingModule({ imports: [Chat], providers: [{ provide: ChatService, useValue: api }] });
    const chat = TestBed.createComponent(Chat).componentInstance;
    await chat.ngOnInit();
    return chat;
  }

  beforeEach(() => localStorage.clear());

  it('streams the reply and continues the same conversation', async () => {
    const chat = await open();
    reply({ type: 'text', value: 'Good ' }, { type: 'text', value: 'fit.' }, { type: 'done', sessionId: 's-1' });
    chat.draft = 'https://example.com/job';
    await chat.send();

    expect(chat.messages().map((m) => [m.role, m.text])).toEqual([
      ['user', 'https://example.com/job'],
      ['ai', 'Good fit.'],
    ]);
    expect(chat.busy()).toBe(false);
    expect(chat.draft).toBe('');

    reply({ type: 'text', value: 'Done.' }, { type: 'done', sessionId: 's-1' });
    chat.draft = 'Resume only';
    await chat.send();
    expect(api.send).toHaveBeenLastCalledWith('Resume only', 's-1', expect.any(AbortSignal));
  });

  it('refreshes the job list after the AI adds or changes a job', async () => {
    const chat = await open();
    const changed = vi.fn();
    chat.jobsChanged.subscribe(changed);

    reply({ type: 'tool', name: 'list_jobs', label: 'Looking at your jobs', changes: false }, { type: 'done', sessionId: null });
    chat.draft = 'Which jobs are active?';
    await chat.send();
    expect(changed).not.toHaveBeenCalled();

    reply({ type: 'tool', name: 'add_job', label: 'Adding the job to your tracker', changes: true }, { type: 'text', value: 'Saved.' }, { type: 'done', sessionId: null });
    chat.draft = 'Add it';
    await chat.send();
    expect(changed).toHaveBeenCalledTimes(1);
  });

  it('shows errors, such as Claude Code not being signed in', async () => {
    const chat = await open();
    reply({ type: 'error', message: "Claude Code isn't signed in", code: 'not-signed-in' });
    chat.draft = 'hi';
    await chat.send();
    expect(chat.messages()[1].error?.code).toBe('not-signed-in');
    expect(chat.busy()).toBe(false);
  });

  it('keeps the conversation until "New chat"', async () => {
    const chat = await open();
    reply({ type: 'text', value: 'Hello' }, { type: 'done', sessionId: 's-9' });
    chat.draft = 'hi';
    await chat.send();

    TestBed.resetTestingModule();
    const reopened = await open();
    expect(reopened.messages().map((m) => m.text)).toEqual(['hi', 'Hello']);
    reply({ type: 'done', sessionId: 's-9' });
    reopened.draft = 'again';
    await reopened.send();
    expect(api.send).toHaveBeenLastCalledWith('again', 's-9', expect.any(AbortSignal));

    reopened.newChat();
    expect(reopened.messages()).toEqual([]);
    TestBed.resetTestingModule();
    expect((await open()).messages()).toEqual([]);
  });

  it('Enter sends, Shift+Enter makes a new line', async () => {
    const chat = await open();
    reply({ type: 'done', sessionId: null });
    chat.draft = 'line one';
    const shiftEnter = new KeyboardEvent('keydown', { key: 'Enter', shiftKey: true });
    chat.onKeydown(shiftEnter);
    expect(api.send).not.toHaveBeenCalled();

    chat.onKeydown(new KeyboardEvent('keydown', { key: 'Enter' }));
    await vi.waitFor(() => expect(api.send).toHaveBeenCalledWith('line one', null, expect.any(AbortSignal)));
  });

  it('offers another AI app when Claude Code is missing', async () => {
    api = { status: vi.fn(async () => ({ available: false, inContainer: false })), send: vi.fn() };
    TestBed.configureTestingModule({ imports: [Chat], providers: [{ provide: ChatService, useValue: api }] });
    const fixture = TestBed.createComponent(Chat);
    const other = vi.fn();
    fixture.componentInstance.useOtherApp.subscribe(other);
    await fixture.componentInstance.ngOnInit();
    fixture.detectChanges();

    const text = (fixture.nativeElement as HTMLElement).textContent ?? '';
    expect(text).toContain('The chat needs Claude Code on this computer');
    const link = [...(fixture.nativeElement as HTMLElement).querySelectorAll('button')].find((b) =>
      b.textContent?.includes('Connect another AI app'),
    )!;
    link.click();
    expect(other).toHaveBeenCalled();
  });

  it('renders the reply as Markdown, with links opening in a new tab', async () => {
    const chat = await open();
    const html = chat.html('**Good fit.** See [the posting](https://example.com/job)');
    expect(html).toContain('<strong>Good fit.</strong>');
    expect(html).toContain('target="_blank"');
  });
});

describe('readEvents', () => {
  it('reads events even when they arrive in pieces', async () => {
    const chunks = ['data: {"type":"text","val', 'ue":"Hi"}\n\ndata: {"type":"done","sessionId":"s"}\n', '\n'];
    const body = new ReadableStream<Uint8Array>({
      start(controller) {
        for (const c of chunks) controller.enqueue(new TextEncoder().encode(c));
        controller.close();
      },
    });
    const events: ChatEvent[] = [];
    for await (const e of readEvents(body)) events.push(e);
    expect(events).toEqual([
      { type: 'text', value: 'Hi' },
      { type: 'done', sessionId: 's' },
    ]);
  });
});
