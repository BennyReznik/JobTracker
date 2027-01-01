import { HttpErrorResponse } from '@angular/common/http';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Job, JobGroup } from './job.model';
import { JobService } from './job.service';
import { FakeJobService, job } from './testing';
import { Tracker } from './tracker';

describe('Tracker', () => {
  let api: FakeJobService;
  let fixture: ComponentFixture<Tracker>;
  let page: HTMLElement;

  const jobs = [
    job({ company: 'Northwind', applied: '2026-12-01', location: 'Springfield' }),
    job({ company: 'Contoso', applied: '2026-12-20', notes: 'Kubernetes and Go' }),
    job({ company: 'Litware', status: 'wishlist' }),
    job({ company: 'Fabrikam', status: 'skipped', notes: 'Springfield, 5 office days' }),
    job({ company: 'Tailspin', status: 'rejected', applied: '2026-11-01' }),
  ];

  /** Opens the tracker like the page does: a saved job comes back in the list. */
  function open(inputs: Record<string, unknown> = {}, wide = false): Tracker {
    vi.stubGlobal('matchMedia', () => ({ matches: wide }));
    vi.stubGlobal('scrollTo', vi.fn());
    api = new FakeJobService();
    TestBed.configureTestingModule({ imports: [Tracker], providers: [{ provide: JobService, useValue: api }] });
    fixture = TestBed.createComponent(Tracker);
    page = fixture.nativeElement as HTMLElement;
    const all = { jobs, followUp: { Northwind: 21 }, remindAfter: 14, today: new Date('2026-12-22T15:00:00'), ...inputs };
    for (const [name, value] of Object.entries(all)) fixture.componentRef.setInput(name, value);
    const tracker = fixture.componentInstance;
    tracker.changed.subscribe((saved: Job) =>
      fixture.componentRef.setInput('jobs', tracker.jobs().map((j) => (j.id === saved.id ? saved : j))),
    );
    fixture.detectChanges();
    return tracker;
  }

  const names = (t: Tracker) => t.visible().map((j) => j.company);
  const counts = (t: Tracker) => (['needsYou', 'inProgress', 'saved', 'closed'] as JobGroup[]).map((g) => t.found()[g].length);
  const text = (selector: string) => {
    fixture.detectChanges();
    return page.querySelector(selector)?.textContent?.replace(/\s+/g, ' ').trim() ?? null;
  };
  /** Picks a status in the drop-down of the job shown. */
  const pickStatus = async (value: string) => {
    fixture.detectChanges();
    const list = page.querySelector<HTMLSelectElement>('.status select')!;
    list.value = value;
    list.dispatchEvent(new Event('change'));
    await vi.waitFor(() => expect(fixture.componentInstance.busy()).toBe(false));
    await Promise.resolve();
    fixture.detectChanges();
    return page.querySelector<HTMLSelectElement>('.status select')!;
  };

  beforeEach(() => localStorage.clear());
  afterEach(() => vi.unstubAllGlobals());

  describe('the groups', () => {
    it('opens on what needs the user, or else on what is in progress', () => {
      expect(names(open())).toEqual(['Northwind']);
      TestBed.resetTestingModule();
      expect(names(open({ followUp: {} }))).toEqual(['Northwind', 'Contoso']);
    });

    it('remembers the group picked', () => {
      open().setGroup('closed');
      TestBed.resetTestingModule();
      expect(names(open())).toEqual(['Fabrikam', 'Tailspin']);
    });

    it('ignores a group it does not know', () => {
      localStorage.setItem('jobTracker.group', 'followUp');
      expect(open().group()).toBe('needsYou');
    });

    it('shows one status of the closed jobs', () => {
      const t = open();
      t.setGroup('closed');
      t.setClosedStatus('rejected');
      expect(names(t)).toEqual(['Tailspin']);
      t.setGroup('saved');
      expect(names(t)).toEqual(['Litware']);
    });

    it('searches all of them, and their numbers show where the matches are', () => {
      const t = open();
      expect(counts(t)).toEqual([1, 1, 1, 2]);
      t.setSearch('springfield');
      expect(counts(t)).toEqual([1, 0, 0, 1]);
      t.setGroup('saved');
      expect(text('.empty')).toContain('No jobs in Saved match the search');
    });
  });

  describe('a row', () => {
    it('says how long the application has waited, and marks it late after the reminder time', () => {
      const t = open();
      expect(text('#job-Northwind .wait.late')).toBe('21 days');
      expect(page.querySelector<HTMLElement>('.fill')!.style.width).toBe('70%');
      t.setGroup('inProgress');
      expect(text('#job-Contoso .wait')).toBe('2 days');
      expect(page.querySelector('.wait.late')).toBeNull();
      t.setGroup('closed');
      expect(text('#job-Tailspin .badge')).toBe('Rejected');
    });

    it('shows the match, and a next step that is due', () => {
      open({
        jobs: [job({ company: 'Acme', status: 'interviewing', nextStep: 'Call', nextDate: '2026-12-21' })],
        followUp: {},
        matches: { Acme: { percent: 72, resume: null } },
      });
      expect(text('#job-Acme .percent.match-high')).toBe('72%');
      expect(text('#job-Acme .next.overdue')).toBe('Next: Call (2026-12-21)');
    });
  });

  describe('the job beside the list', () => {
    it('is the first one when there is room, and the one picked', async () => {
      const t = open({}, true);
      expect(t.selected()?.company).toBe('Northwind');
      t.setGroup('closed');
      fixture.detectChanges();
      expect(t.selected()?.company).toBe('Fabrikam');
      t.select(jobs[4]);
      expect(text('.detail h2')).toBe('Tailspin');
      await vi.waitFor(() => expect(text('app-match-view')).toContain("the posting's text isn't here"));
    });

    it('takes the place of the list on a narrow screen', () => {
      const t = open();
      expect(t.selected()).toBeNull();
      page.querySelector<HTMLElement>('#job-Northwind')!.click();
      expect(text('.panes.picked .detail h2')).toBe('Northwind');
      page.querySelector<HTMLElement>('.back')!.click();
      expect(t.selected()).toBeNull();
    });

    it('is the one the page points to, in its group, whatever was searched', () => {
      const t = open();
      t.setSearch('something else');
      fixture.componentRef.setInput('target', { jobId: 'Tailspin' });
      fixture.detectChanges();
      expect(t.group()).toBe('closed');
      expect(t.selected()?.company).toBe('Tailspin');
      expect(t.search()).toBe('');
    });
  });

  describe('changing the status', () => {
    it('saves at once, says where the job went, and can be undone', async () => {
      const t = open({}, true);
      await pickStatus('rejected');
      expect(api.update).toHaveBeenCalledWith('Northwind', expect.objectContaining({ status: 'rejected', location: 'Springfield' }), jobs[0].updatedUtc);
      expect(text('.changed span')).toBe('Saved as Rejected, now in Closed.');
      expect(t.selected()?.company).toBe('Northwind');
      expect(names(t)).toEqual([]);

      page.querySelector<HTMLElement>('.changed button')!.click();
      await vi.waitFor(() => expect(t.change()).toBeNull());
      expect(t.selected()?.status).toBe('applied');
      expect(names(t)).toEqual(['Northwind']);
      // The version saved by the first change, not the one before it.
      expect(api.update.mock.lastCall![2]).toBe('2026-12-06T10:00:00Z');
    });

    it('to Applied sets the date when there is none, and Undo removes it', async () => {
      const t = open();
      t.setGroup('saved');
      t.select(jobs[2]);
      await pickStatus('applied');
      expect(api.saved[0].applied).toBe(new Date().toLocaleDateString('sv'));   // yyyy-mm-dd
      await t.undo(t.change()!);
      expect(api.saved[1]).toMatchObject({ status: 'wishlist', applied: null });
    });

    it('does not overwrite what the AI app changed meanwhile, and shows it', async () => {
      const t = open({}, true);
      const byAi = { ...jobs[0], status: 'interviewing', updatedUtc: '2026-12-22T09:00:00Z' } as Job;
      api.update.mockRejectedValueOnce(new HttpErrorResponse({ status: 409, error: byAi }));
      const list = await pickStatus('rejected');
      expect(t.selected()).toEqual(byAi);
      expect(list.value).toBe('interviewing');
      expect(t.error()).toContain('changed meanwhile');
      expect(t.change()).toBeNull();
    });

    it('goes back to the real status when saving fails', async () => {
      const t = open({}, true);
      api.update.mockRejectedValueOnce(new Error('offline'));
      const list = await pickStatus('rejected');
      expect(list.value).toBe('applied');
      expect(t.error()).toContain('Could not save');
      expect(t.selected()?.status).toBe('applied');
    });
  });

  it('remembers the sort order', () => {
    open().setSort('status');
    expect(localStorage.getItem('jobTracker.sort')).toBe('status');
    TestBed.resetTestingModule();
    expect(open().sort()).toBe('status');
  });

  it('asks about the applications sent long ago', () => {
    const t = open({ longAgo: [jobs[0]] });
    const asked = vi.fn();
    t.closeLongAgo.subscribe(asked);
    expect(text('.remind summary')).toBe('1 was sent 30 days ago or more. Close it as No response?');
    expect(text('.remind li')).toBe('Northwind, Engineer');
    page.querySelector<HTMLElement>('.choices button')!.click();
    expect(asked).toHaveBeenCalledTimes(1);
    t.setGroup('inProgress');
    expect(text('.remind')).toBeNull();
  });
});
