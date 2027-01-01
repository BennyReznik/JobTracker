import { TestBed } from '@angular/core/testing';
import { Chat } from './chat';
import { ChatAgent, ChatEvent, ChatService, readEvents } from './chat.service';

const claude: ChatAgent = { id: 'claude', name: 'Claude Code', installed: true, setupSteps: ['Install Claude Code from https://claude.com/claude-code.', 'Run `claude` and sign in.'] };
const copilot: ChatAgent = { id: 'copilot', name: 'GitHub Copilot', installed: false, setupSteps: ['Install it: `winget install GitHub.Copilot`.', 'Run `copilot login`.'] };

describe('Chat', () => {
  let api: { status: ReturnType<typeof vi.fn>; send: ReturnType<typeof vi.fn> };

  /** Makes the next reply consist of these events. */
  function reply(...events: ChatEvent[]): void {
    api.send.mockImplementationOnce(async function* () {
      yield* events;
    });
  }

  function setUp(agents: ChatAgent[]) {
    api = { status: vi.fn(async () => ({ agents, inContainer: false })), send: vi.fn() };
    TestBed.configureTestingModule({ imports: [Chat], providers: [{ provide: ChatService, useValue: api }] });
    return TestBed.createComponent(Chat);
  }

  async function open(agents: ChatAgent[] = [claude, copilot]): Promise<Chat> {
    const chat = setUp(agents).componentInstance;
    await chat.ngOnInit();
    return chat;
  }

  beforeEach(() => localStorage.clear());

  it('puts text it is given in the message box', async () => {
    const fixture = setUp([claude]);
    fixture.componentRef.setInput('prefill', { text: 'Check the fit of this job: Acme' });
    fixture.detectChanges();
    await fixture.whenStable();
    expect(fixture.componentInstance.draft).toBe('Check the fit of this job: Acme');
  });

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
    expect(api.send).toHaveBeenLastCalledWith('claude', 'Resume only', 's-1', expect.any(AbortSignal));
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

  it('shows errors, such as the AI not being signed in', async () => {
    const chat = await open();
    reply({ type: 'error', message: "Claude Code isn't signed in. Run `claude` and sign in.", code: 'not-signed-in' });
    chat.draft = 'hi';
    await chat.send();
    expect(chat.messages()[1].error?.code).toBe('not-signed-in');
    expect(chat.inline(chat.messages()[1].error!.message)).toContain('<code>claude</code>');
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
    expect(api.send).toHaveBeenLastCalledWith('claude', 'again', 's-9', expect.any(AbortSignal));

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
    await vi.waitFor(() => expect(api.send).toHaveBeenCalledWith('claude', 'line one', null, expect.any(AbortSignal)));
  });

  describe('choosing the AI', () => {
    it('picks an installed AI and remembers the choice', async () => {
      const chat = await open([{ ...claude, installed: false }, { ...copilot, installed: true }]);
      expect(chat.agentId()).toBe('copilot');
      expect(chat.ready()).toBe(true);

      chat.chooseAgent({ ...claude, installed: true });
      TestBed.resetTestingModule();
      expect((await open([claude, { ...copilot, installed: true }])).agentId()).toBe('claude');
    });

    it('greys out an AI that is not installed, and a click shows how to set it up', async () => {
      const fixture = setUp([claude, copilot]);
      await fixture.componentInstance.ngOnInit();
      fixture.detectChanges();
      const el = fixture.nativeElement as HTMLElement;
      const pick = (name: string) => [...el.querySelectorAll<HTMLButtonElement>('button.agent')].find((b) => b.textContent?.includes(name))!;

      [...el.querySelectorAll('button')].find((b) => b.textContent?.trim() === 'Switch')!.click();
      fixture.detectChanges();
      expect(pick('GitHub Copilot').classList).toContain('missing');
      expect(pick('GitHub Copilot').textContent).toContain('not installed');
      expect(pick('Claude Code').getAttribute('aria-checked')).toBe('true');

      pick('GitHub Copilot').click();
      fixture.detectChanges();
      await fixture.whenStable();   // ngModel disables the box a moment later
      fixture.detectChanges();
      expect(el.textContent).toContain("GitHub Copilot isn't installed on this computer");
      expect(el.querySelector('.setup code')?.textContent).toBe('winget install GitHub.Copilot');
      expect(el.querySelector<HTMLTextAreaElement>('textarea')!.disabled).toBe(true);
      expect(fixture.componentInstance.ready()).toBe(false);

      // After installing it, "Check again" finds it.
      api.status.mockResolvedValue({ agents: [claude, { ...copilot, installed: true }], inContainer: false });
      [...el.querySelectorAll('button')].find((b) => b.textContent?.includes('Check again'))!.click();
      await vi.waitFor(() => expect(fixture.componentInstance.ready()).toBe(true));
      expect(fixture.componentInstance.agentId()).toBe('copilot');
    });

    it('shows only the chosen AI and a Switch button, and the list on request', async () => {
      const fixture = setUp([claude, { ...copilot, installed: true }]);
      await fixture.componentInstance.ngOnInit();
      fixture.detectChanges();
      const el = fixture.nativeElement as HTMLElement;
      const chat = fixture.componentInstance;

      expect(el.querySelectorAll('button.agent').length).toBe(0);
      expect(el.querySelector('.agents .current')?.textContent).toBe('Claude Code');

      [...el.querySelectorAll('button')].find((b) => b.textContent?.trim() === 'Switch')!.click();
      fixture.detectChanges();
      expect(el.querySelectorAll('button.agent').length).toBe(2);

      chat.chooseAgent({ ...copilot, installed: true });
      fixture.detectChanges();
      expect(el.querySelectorAll('button.agent').length).toBe(0);
      expect(el.querySelector('.agents .current')?.textContent).toBe('GitHub Copilot');

      // Choosing one that isn't installed keeps the list open, so another can be picked.
      chat.picking.set(true);
      chat.chooseAgent({ ...copilot, id: 'other', name: 'Other', installed: false });
      expect(chat.showAgentList()).toBe(true);
    });

    it('starts a new conversation when another AI takes over', async () => {
      const chat = await open([claude, { ...copilot, installed: true }]);
      reply({ type: 'text', value: 'Hi' }, { type: 'done', sessionId: 's-claude' });
      chat.draft = 'hi';
      await chat.send();

      chat.chooseAgent({ ...copilot, installed: true });
      expect(chat.messages().at(-1)).toEqual(expect.objectContaining({ role: 'note' }));
      reply({ type: 'done', sessionId: 's-copilot' });
      chat.draft = 'hello';
      await chat.send();
      expect(api.send).toHaveBeenLastCalledWith('copilot', 'hello', null, expect.any(AbortSignal));
    });

    it('offers another AI app when none is installed', async () => {
      const fixture = setUp([{ ...claude, installed: false }, copilot]);
      const other = vi.fn();
      fixture.componentInstance.useOtherApp.subscribe(other);
      await fixture.componentInstance.ngOnInit();
      fixture.detectChanges();

      const el = fixture.nativeElement as HTMLElement;
      expect(el.textContent).toContain("Claude Code isn't installed on this computer");
      expect(el.querySelector('.setup a')?.getAttribute('href')).toBe('https://claude.com/claude-code');
      [...el.querySelectorAll('button')].find((b) => b.textContent?.includes('Connect another AI app'))!.click();
      expect(other).toHaveBeenCalled();
    });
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
