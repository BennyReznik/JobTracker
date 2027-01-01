import { TestBed } from '@angular/core/testing';
import { App } from './app';
import { AppInfo, Job, Update } from './jobs/job.model';
import { JobService } from './jobs/job.service';
import { FakeJobService, job } from './jobs/testing';

describe('App', () => {
  let api: FakeJobService;

  async function start(jobs: Job[] = [], connected = true, update: Update | null = null): Promise<App> {
    api = new FakeJobService();
    api.jobs = jobs;
    api.connected = connected;
    api.newRelease = update;
    TestBed.configureTestingModule({ imports: [App], providers: [{ provide: JobService, useValue: api }] });
    const fixture = TestBed.createComponent(App);
    await fixture.componentInstance.ngOnInit();
    return fixture.componentInstance;
  }

  beforeEach(() => {
    localStorage.clear();
    history.replaceState(null, '', location.pathname);
  });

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

  describe('the reminder about jobs without a response', () => {
    const jobs = [
      job({ company: 'Northwind', applied: '2020-01-01' }),
      job({ company: 'Contoso', applied: '2020-01-01', status: 'rejected' }),
      job({ company: 'Fabrikam', applied: '2020-02-01' }),
    ];
    const names = (app: App) => app.visible().map((j) => j.company);

    it('counts the jobs and shows them on request', async () => {
      const app = await start(jobs);
      expect(app.followUpCount()).toBe(2);
      app.showFollowUp();
      expect(app.page()).toBe('tracker');
      expect(names(app)).toEqual(['Northwind', 'Fabrikam']);
    });

    it('is put off for one job or for all', async () => {
      const app = await start(jobs);
      api.remindLater.mockResolvedValue(new Date().toLocaleDateString('sv'));   // yyyy-mm-dd
      await app.remindLater(['Northwind']);
      expect(Object.keys(app.followUp())).toEqual(['Fabrikam']);
      await app.remindLater();
      expect(api.remindLater).toHaveBeenLastCalledWith(['Fabrikam']);
      expect(app.followUpCount()).toBe(0);
    });

    it('is saved when changed, and turning it off goes back to all jobs', async () => {
      const app = await start(jobs);
      app.showFollowUp();
      await app.setRemindAfter(0);
      expect(api.saveSettings).toHaveBeenCalledWith({ leaveFrom: '08:00', leaveTo: '09:00', remindAfterDays: 0 });
      expect(app.followUpCount()).toBe(0);
      expect(names(app)).toHaveLength(3);
    });

    it('keeps the old setting when saving fails', async () => {
      const app = await start(jobs);
      api.saveSettings.mockRejectedValueOnce(new Error('offline'));
      await app.setRemindAfter(30);
      expect(app.remindAfter()).toBe(14);
      expect(app.error()).toContain('Could not save');
    });
  });

  describe('the question about jobs applied to long ago', () => {
    const daysAgo = (days: number) => {
      const date = new Date();
      date.setDate(date.getDate() - days);
      return date.toLocaleDateString('sv');   // yyyy-mm-dd
    };
    const jobs = () => [
      job({ company: 'Northwind', applied: daysAgo(40) }),
      job({ company: 'Contoso', applied: daysAgo(20) }),
      job({ company: 'Fabrikam', applied: daysAgo(30) }),
      job({ company: 'Litware', applied: daysAgo(40), status: 'interviewing' }),
    ];
    const status = (app: App, id: string) => app.jobs().find((j) => j.id === id)?.status;

    it('names them, and closes only those as No response', async () => {
      const app = await start(jobs());
      expect(app.followUpCount()).toBe(3);
      expect(app.longAgo().map((j) => j.company)).toEqual(['Northwind', 'Fabrikam']);
      await app.closeNoResponse();
      expect(api.closeNoResponse).toHaveBeenCalledWith(['Northwind', 'Fabrikam']);
      expect(status(app, 'Northwind')).toBe('noResponse');
      expect(status(app, 'Contoso')).toBe('applied');
      expect(app.longAgo()).toEqual([]);
      expect(app.counts()['noResponse']).toBe(2);
      expect(app.counts()['active']).toBe(2);
    });

    it('closes one job from its card', async () => {
      const app = await start(jobs());
      await app.closeNoResponse(['Contoso']);
      expect(status(app, 'Contoso')).toBe('noResponse');
      expect(app.longAgo()).toHaveLength(2);
    });

    it('waits when the user keeps waiting', async () => {
      const app = await start(jobs());
      api.remindLater.mockResolvedValue(daysAgo(0));
      await app.keepWaiting();
      expect(api.remindLater).toHaveBeenCalledWith(['Northwind', 'Fabrikam']);
      expect(app.longAgo()).toEqual([]);
      expect(status(app, 'Northwind')).toBe('applied');
    });

    it('never comes with reminders off', async () => {
      const app = await start(jobs());
      await app.setRemindAfter(0);
      expect(app.longAgo()).toEqual([]);
    });

    it('leaves the jobs as they are when closing fails', async () => {
      const app = await start(jobs());
      api.closeNoResponse.mockRejectedValueOnce(new Error('offline'));
      await app.closeNoResponse();
      expect(status(app, 'Northwind')).toBe('applied');
      expect(app.error()).toContain('Could not close');
    });
  });

  describe('the match with the resume', () => {
    it('is shown on the cards of the jobs that have one', async () => {
      api = new FakeJobService();
      api.jobs = [job({ company: 'Northwind' }), job({ company: 'Contoso', resume: 'Full stack' })];
      api.matches = { matches: { Northwind: { percent: 72, resume: null }, Contoso: { percent: 0, resume: 'Full stack' } }, reading: 0 };
      TestBed.configureTestingModule({ imports: [App], providers: [{ provide: JobService, useValue: api }] });
      history.replaceState(null, '', '#tracker');
      const fixture = TestBed.createComponent(App);
      const page = fixture.nativeElement as HTMLElement;
      await vi.waitFor(() => {
        fixture.detectChanges();
        expect(page.querySelectorAll('.card .percent').length).toBe(2);
      });
      expect(page.querySelector('#job-Northwind .percent.match-high')?.textContent).toBe('72% match');
      expect(page.querySelector('#job-Northwind .resume-name')).toBeNull();
      expect(page.querySelector('#job-Contoso .marks')?.textContent).toContain('0% match');
      expect(page.querySelector('#job-Contoso .resume-name')?.textContent).toBe('Full stack');
      expect(page.querySelector('#job-Contoso')?.textContent).toContain('sent Full stack');
      expect(page.querySelector('.reading')).toBeNull();
    });

    it('is asked for again while postings are being read, and after a job is saved', async () => {
      const app = await start([job({ company: 'Northwind' })]);
      await vi.waitFor(() => expect(api.getMatches).toHaveBeenCalledTimes(1));
      vi.useFakeTimers();
      try {
        api.matches = { matches: {}, reading: 1 };
        app.showSaved(job({ company: 'Contoso' }));
        await vi.advanceTimersByTimeAsync(0);
        expect(app.reading()).toBe(1);
        api.matches = { matches: { Contoso: { percent: 40, resume: null } }, reading: 0 };
        await vi.advanceTimersByTimeAsync(60_000);
        expect(app.matches()).toEqual({ Contoso: { percent: 40, resume: null } });
        expect(api.getMatches).toHaveBeenCalledTimes(3);
      } finally {
        vi.useRealTimers();
      }
    });
  });

  describe('a new version', () => {
    const update: Update = { version: '1.7.0', url: 'https://github.com/BennyReznik/JobTracker/releases/tag/v1.7.0', current: '1.6.3' };

    /** Starts the page with GitHub answering `u`, and waits for the page to ask. */
    async function startWithUpdate(u: Update | null): Promise<App> {
      const app = await start([], true, u);
      await vi.waitFor(() => expect(api.getUpdate).toHaveBeenCalled());
      await vi.waitFor(() => expect(api.getUpdate.mock.results[0]?.type).toBe('return'));
      await api.getUpdate.mock.results[0].value;
      await Promise.resolve();
      return app;
    }

    it('says a newer release is out', async () => {
      const app = await startWithUpdate(update);
      expect(app.update()).toEqual(update);
    });

    it('hides it with Later until the next release', async () => {
      const app = await startWithUpdate(update);
      app.updateLater();
      expect(app.update()).toBeNull();
      TestBed.resetTestingModule();
      expect((await startWithUpdate(update)).update()).toBeNull();
      TestBed.resetTestingModule();
      expect((await startWithUpdate({ ...update, version: '1.8.0' })).update()?.version).toBe('1.8.0');
    });

    it('shows nothing when there is no newer release', async () => {
      expect((await startWithUpdate(null)).update()).toBeNull();
    });

    it('asks again later, so a page left open hears of a release, but not while updating', async () => {
      const app = await startWithUpdate(null);
      api.newRelease = update;
      app.updating.set(true);
      await app.checkForUpdate();
      expect(app.update()).toBeNull();

      app.updating.set(false);
      await app.checkForUpdate();
      expect(app.update()).toEqual(update);

      // The same version again keeps the bar as it is.
      const shown = app.update();
      api.newRelease = { ...update };
      await app.checkForUpdate();
      expect(app.update()).toBe(shown);
    });
  });

  describe('where the data is kept (the downloaded program has no window)', () => {
    async function startWith(info: Partial<AppInfo>): Promise<App> {
      api = new FakeJobService();
      api.appInfo = { name: 'JobTracker', standalone: true, dataDirectory: null, copiedFrom: null, ...info };
      TestBed.configureTestingModule({ imports: [App], providers: [{ provide: JobService, useValue: api }] });
      const app = TestBed.createComponent(App).componentInstance;
      await app.ngOnInit();
      await vi.waitFor(() => expect(api.getAppInfo).toHaveBeenCalled());
      await api.getAppInfo.mock.results[0].value;
      await Promise.resolve();
      return app;
    }

    it('says where the data is once, until OK', async () => {
      const app = await startWith({ dataDirectory: 'C:\\Users\\me\\Documents\\JobTracker' });
      expect(app.dataNotice()).toContain('C:\\Users\\me\\Documents\\JobTracker');
      app.dataNoticeOk();
      expect(app.dataNotice()).toBeNull();
      TestBed.resetTestingModule();
      expect((await startWith({ dataDirectory: 'C:\\Users\\me\\Documents\\JobTracker' })).dataNotice()).toBeNull();
    });

    it('says when the data was copied from an older copy, even after OK', async () => {
      const app = await startWith({ dataDirectory: 'D:\\data' });
      app.dataNoticeOk();
      TestBed.resetTestingModule();
      const copied = await startWith({ dataDirectory: 'D:\\data', copiedFrom: 'C:\\Downloads\\JobTracker-win-x64' });
      expect(copied.dataNotice()).toContain('older copy in C:\\Downloads\\JobTracker-win-x64');
    });

    it('says nothing in Docker or development', async () => {
      expect((await startWith({ standalone: false })).dataNotice()).toBeNull();
    });

    it('after an update, waits for what happened to the old folder and says so', async () => {
      api = new FakeJobService();
      const base: AppInfo = { name: 'JobTracker', version: '1.8.0', standalone: true, dataDirectory: 'D:\\data', copiedFrom: null };
      const removing = { ...base, updated: { from: 'C:\\Apps\\JobTracker-1.7.0', message: null } };
      const done = { ...base, updated: { from: 'C:\\Apps\\JobTracker-1.7.0', message: 'The old version in C:\\Apps\\JobTracker-1.7.0 was moved to the Recycle Bin.' } };
      api.getAppInfo.mockResolvedValueOnce(removing).mockResolvedValueOnce(removing).mockResolvedValue(done);
      TestBed.configureTestingModule({ imports: [App], providers: [{ provide: JobService, useValue: api }] });
      const app = TestBed.createComponent(App).componentInstance;
      app.removalPollMs = 1;
      await app.ngOnInit();
      await vi.waitFor(() => expect(app.dataNotice()).toContain('Recycle Bin'));
      expect(app.dataNotice()).toContain("You're now on Job Tracker 1.8.0");
      expect(app.standalone()).toBe(true);
    });
  });

  describe('the two pages', () => {
    it('opens on the job board, with the chat closed', async () => {
      const app = await start();
      expect(app.page()).toBe('board');
      expect(app.chatOpen()).toBe(false);
    });

    it('switches pages and keeps the page in the address, for reload and Back', async () => {
      const app = await start();
      app.show('tracker');
      expect(app.page()).toBe('tracker');
      expect(location.hash).toBe('#tracker');
      TestBed.resetTestingModule();
      const reloaded = await start();
      expect(reloaded.page()).toBe('tracker');
      location.hash = 'board';
      await vi.waitFor(() => expect(reloaded.page()).toBe('board'));
    });

    it('shows a job just applied to in the tracker, whatever was filtered there', async () => {
      const app = await start();
      app.setFilter('rejected');
      app.search.set('something else');
      api.jobs = [job({ id: 'j1', company: 'Acme', status: 'applied' })];
      await app.showInTracker('j1');
      expect(app.page()).toBe('tracker');
      expect(app.visible().map((j) => j.id)).toEqual(['j1']);
      expect(app.highlighted()).toBe('j1');
    });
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
      app.show('tracker');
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

  describe('the job list after the Add/Edit window', () => {
    it('adds a new job at the top and replaces an edited one', async () => {
      const app = await start([job({ company: 'Acme', status: 'applied' })]);
      app.showSaved(job({ company: 'Fabrikam' }));
      expect(app.jobs().map((j) => j.company)).toEqual(['Fabrikam', 'Acme']);
      app.showSaved(job({ company: 'Acme', status: 'interviewing' }));
      expect(app.jobs().map((j) => [j.company, j.status])).toEqual([['Fabrikam', 'applied'], ['Acme', 'interviewing']]);
    });

    it('takes a deleted job off the list', async () => {
      const app = await start([job({ company: 'Acme' }), job({ company: 'Fabrikam' })]);
      app.removeFromList('Acme');
      expect(app.jobs().map((j) => j.company)).toEqual(['Fabrikam']);
    });

    it('remembers the sort order', async () => {
      const app = await start();
      app.setSort('status');
      expect(localStorage.getItem('jobTracker.sort')).toBe('status');
    });
  });

  describe('the job board', () => {
    it('shows how many jobs match, and updates it on refresh', async () => {
      const app = await start();
      api.foundCount = 3;
      await app.checkFound();
      expect(app.foundCount()).toBe(3);
      api.foundCount = 1;
      await app.refresh();
      expect(app.foundCount()).toBe(1);
    });

    it('Check fit opens the chat with the question', async () => {
      const app = await start();
      app.checkFit('Check the fit of this job: Acme');
      expect(app.chatOpen()).toBe(true);
      expect(app.chatPrefill()).toEqual({ text: 'Check the fit of this job: Acme' });
    });
  });
});
