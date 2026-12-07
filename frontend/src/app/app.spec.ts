import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { App } from './app';
import { Job, JobInput } from './job.model';
import { JobService } from './job.service';

/** A JobService that keeps everything in memory. */
class FakeJobService {
  jobs: Job[] = [];
  connected = true;
  saved: JobInput[] = [];

  list = vi.fn(async () => this.jobs);
  getSettings = vi.fn(async () => ({ leaveFrom: '08:00', leaveTo: '09:00' }));
  saveSettings = vi.fn(async () => undefined);
  getAiStatus = vi.fn(async () => ({ connected: this.connected }));
  create = vi.fn(async (input: JobInput) => {
    this.saved.push(input);
    return { ...input, id: 'new', updatedUtc: '2026-12-06T10:00:00Z' } as Job;
  });
  update = vi.fn(async (id: string, input: JobInput, _openedVersion?: string) => {
    this.saved.push(input);
    return { ...input, id, updatedUtc: '2026-12-06T10:00:00Z' } as Job;
  });
  remove = vi.fn(async () => undefined);
}

const job = (over: Partial<Job>): Job => ({
  id: over.company ?? 'id',
  company: 'Acme',
  role: 'Engineer',
  status: 'applied',
  applied: null,
  nextStep: null,
  nextDate: null,
  url: null,
  notes: null,
  location: null,
  carMin: null,
  carMax: null,
  carNote: null,
  transitMin: null,
  transitMax: null,
  transitNote: null,
  updatedUtc: '2026-12-01T10:00:00Z',
  ...over,
});

describe('App', () => {
  let api: FakeJobService;

  async function start(jobs: Job[] = [], connected = true): Promise<App> {
    api = new FakeJobService();
    api.jobs = jobs;
    api.connected = connected;
    TestBed.configureTestingModule({ imports: [App], providers: [{ provide: JobService, useValue: api }] });
    const fixture = TestBed.createComponent(App);
    await fixture.componentInstance.ngOnInit();
    return fixture.componentInstance;
  }

  beforeEach(() => localStorage.clear());

  describe('filters and search', () => {
    const jobs = [
      job({ company: 'Northwind', status: 'interviewing', location: 'Springfield' }),
      job({ company: 'Contoso', status: 'rejected', notes: 'Kubernetes and Go' }),
      job({ company: 'Fabrikam', status: 'skipped' }),
      job({ company: 'Litware', status: 'wishlist' }),
    ];

    it('counts each status and the active ones', async () => {
      const app = await start(jobs);
      expect(app.counts()['all']).toBe(4);
      expect(app.counts()['active']).toBe(2);
      expect(app.counts()['skipped']).toBe(1);
    });

    it('filters by status tile and remembers the choice', async () => {
      const app = await start(jobs);
      app.setFilter('active');
      expect(app.visible().map((j) => j.company)).toEqual(['Northwind', 'Litware']);
      app.setFilter('rejected');
      expect(app.visible().map((j) => j.company)).toEqual(['Contoso']);
      expect(localStorage.getItem('jobTracker.filter')).toBe('rejected');
    });

    it('searches company, role, location and notes, ignoring case', async () => {
      const app = await start(jobs);
      app.search.set('springfield');
      expect(app.visible().map((j) => j.company)).toEqual(['Northwind']);
      app.search.set('KUBERNETES');
      expect(app.visible().map((j) => j.company)).toEqual(['Contoso']);
    });
  });

  describe('sorting', () => {
    const jobs = [
      job({ company: 'A', status: 'rejected', applied: '2026-11-01' }),
      job({ company: 'B', status: 'offer', applied: null }),
      job({ company: 'C', status: 'applied', applied: '2026-12-01' }),
    ];

    it('sorts by applied date with undated jobs last', async () => {
      const app = await start(jobs);
      app.setSort('applied-desc');
      expect(app.visible().map((j) => j.company)).toEqual(['C', 'A', 'B']);
      app.setSort('applied-asc');
      expect(app.visible().map((j) => j.company)).toEqual(['A', 'C', 'B']);
    });

    it('sorts by how far along each job is', async () => {
      const app = await start(jobs);
      app.setSort('status');
      expect(app.visible().map((j) => j.company)).toEqual(['B', 'C', 'A']);
    });
  });

  describe('commute', () => {
    it('shows arrival times from the leave-home window', async () => {
      const app = await start();
      expect(app.arrival(30, 50)).toBe('08:30–09:50');
      expect(app.arrival(null, 40)).toBe('08:40–09:40');
      expect(app.arrival(null, null)).toBeNull();
    });

    it('wraps past midnight', async () => {
      const app = await start();
      app.leaveFrom.set('23:30');
      app.leaveTo.set('23:45');
      expect(app.arrival(45, 60)).toBe('00:15–00:45');
    });

    it('shows durations', async () => {
      const app = await start();
      expect(app.duration(15, 30)).toBe('15–30 min');
      expect(app.duration(20, 20)).toBe('20 min');
      expect(app.duration(null, 25)).toBe('25 min');
      expect(app.duration(null, null)).toBeNull();
    });
  });

  describe('next step due', () => {
    const inDays = (n: number) => {
      const d = new Date();
      d.setDate(d.getDate() + n);
      return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
    };

    it('flags overdue and soon', async () => {
      const app = await start();
      expect(app.dueState(job({ nextDate: inDays(-1) }))).toBe('overdue');
      expect(app.dueState(job({ nextDate: inDays(0) }))).toBe('soon');
      expect(app.dueState(job({ nextDate: inDays(3) }))).toBe('soon');
      expect(app.dueState(job({ nextDate: inDays(4) }))).toBeNull();
      expect(app.dueState(job({ nextDate: null }))).toBeNull();
    });
  });

  it('opens the chat when the app starts', async () => {
    expect((await start()).chatOpen()).toBe(true);
  });

  it('keeps a connection to the program and says when it has stopped', async () => {
    const opened: { url: string; onopen?: () => void; onerror?: () => void }[] = [];
    vi.stubGlobal(
      'EventSource',
      class {
        onopen?: () => void;
        onerror?: () => void;
        constructor(public url: string) {
          opened.push(this);
        }
      },
    );
    try {
      const app = await start();
      expect(opened.map((e) => e.url)).toEqual(['/api/presence']);
      opened[0].onerror!();
      expect(app.stopped()).toBe(true);
      opened[0].onopen!();   // started again: the browser reconnected
      expect(app.stopped()).toBe(false);
    } finally {
      vi.unstubAllGlobals();
    }
  });

  describe('Start-here hint on the Chat button, once the chat is closed', () => {
    async function closedChat(connected: boolean): Promise<App> {
      const app = await start([], connected);
      app.chatOpen.set(false);
      return app;
    }

    it('shows until an AI app has connected', async () => {
      expect((await closedChat(false)).showChatHint()).toBe(true);
      TestBed.resetTestingModule();
      expect((await closedChat(true)).showChatHint()).toBe(false);
    });

    it('hides while a window is open', async () => {
      const app = await closedChat(false);
      app.openNew();
      expect(app.showChatHint()).toBe(false);
      app.closeDialog();
      app.profileOpen.set(true);
      expect(app.showChatHint()).toBe(false);
      app.profileOpen.set(false);
      app.chatOpen.set(true);
      expect(app.showChatHint()).toBe(false);
      app.chatOpen.set(false);
      app.openConnect();
      expect(app.showChatHint()).toBe(false);
    });

    it('"Not now" hides it from then on, but the button keeps its dot', async () => {
      const app = await closedChat(false);
      app.dismissChatHint();
      expect(app.showChatHint()).toBe(false);
      expect(app.aiConnected()).toBe(false);

      TestBed.resetTestingModule();
      expect((await closedChat(false)).showChatHint()).toBe(false);
    });

    it('goes away after Refresh once the AI app has connected', async () => {
      const app = await closedChat(false);
      api.connected = true;
      await app.refresh();
      expect(app.showChatHint()).toBe(false);
      expect(app.aiConnected()).toBe(true);
    });
  });

  describe('saving', () => {
    it('trims text and sends empty fields as null', async () => {
      const app = await start();
      app.openNew();
      app.form = {
        ...app.form,
        company: '  Fabrikam ',
        role: ' Senior Platform Engineer ',
        location: '   ',
        notes: ' Hybrid ',
        carMin: '' as unknown as number,
        carMax: '45' as unknown as number,
      };
      await app.save();

      expect(api.saved[0]).toMatchObject({
        company: 'Fabrikam',
        role: 'Senior Platform Engineer',
        location: null,
        notes: 'Hybrid',
        carMin: null,
        carMax: 45,
      });
      expect(app.jobs()[0].company).toBe('Fabrikam');
      expect(app.dialogOpen()).toBe(false);
    });

    it('does nothing without a company or role', async () => {
      const app = await start();
      app.openNew();
      await app.save();
      expect(api.create).not.toHaveBeenCalled();
      expect(app.dialogOpen()).toBe(true);
    });

    it('shows an error when saving fails and keeps the window open', async () => {
      const app = await start();
      api.create.mockRejectedValueOnce(new Error('offline'));
      app.openNew();
      app.form.company = 'Acme';
      await app.save();
      expect(app.error()).toContain('Saving failed');
      expect(app.dialogOpen()).toBe(true);
    });

    it("shows the server's reason when a field is wrong", async () => {
      const app = await start();
      api.create.mockRejectedValueOnce(
        new HttpErrorResponse({
          status: 400,
          error: { errors: { carMax: ['Car max (20 min) is less than car min (45 min).'] } },
        }),
      );
      app.openNew();
      app.form.company = 'Acme';
      await app.save();
      expect(app.error()).toBe('Car max (20 min) is less than car min (45 min).');
      expect(app.dialogOpen()).toBe(true);

      app.openNew();
      expect(app.error()).toBeNull();
    });

    it('replaces the edited job in the list', async () => {
      const app = await start([job({ company: 'Acme', status: 'applied' })]);
      app.openEdit(app.jobs()[0]);
      app.form.status = 'interviewing';
      await app.save();
      // Sends the version the window opened, so the server can refuse if the job changed meanwhile.
      expect(api.update).toHaveBeenCalledWith(
        'Acme',
        expect.objectContaining({ status: 'interviewing' }),
        '2026-12-01T10:00:00Z',
      );
      expect(app.jobs()[0].status).toBe('interviewing');
    });
  });

  describe('when the AI app changed the job after the Edit window opened', () => {
    const byAi = job({ company: 'Acme', status: 'interviewing', notes: 'Call on Monday', updatedUtc: '2026-12-06T09:00:00Z' });

    async function saveStale(): Promise<App> {
      const app = await start([job({ company: 'Acme', status: 'applied' })]);
      api.update.mockRejectedValueOnce(new HttpErrorResponse({ status: 409, error: byAi }));
      app.openEdit(app.jobs()[0]);
      app.form.status = 'rejected';
      await app.save();
      return app;
    }

    it('keeps the window and the edits, and shows the newer version in the list', async () => {
      const app = await saveStale();
      expect(app.dialogOpen()).toBe(true);
      expect(app.conflict()).toEqual(byAi);
      expect(app.form.status).toBe('rejected');
      expect(app.jobs()[0].status).toBe('interviewing');
      expect(app.error()).toBeNull();
    });

    it('"Load the latest" replaces the edits with the newer version', async () => {
      const app = await saveStale();
      app.loadLatest();
      expect(app.conflict()).toBeNull();
      expect(app.form.status).toBe('interviewing');
      expect(app.form.notes).toBe('Call on Monday');
      expect(app.dialogOpen()).toBe(true);
    });

    it('"Save mine anyway" saves the edits over the newer version', async () => {
      const app = await saveStale();
      await app.saveMineAnyway();
      expect(api.update).toHaveBeenLastCalledWith('Acme', expect.objectContaining({ status: 'rejected' }), '2026-12-06T09:00:00Z');
      expect(app.jobs()[0].status).toBe('rejected');
      expect(app.conflict()).toBeNull();
      expect(app.dialogOpen()).toBe(false);
    });
  });
});
