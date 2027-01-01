import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { Board, PAGE } from './board';
import { Companies } from './companies';
import { FoundJob, FoundJobDetails, SearchService, WatchedCompany, today } from './search.service';

const foundJob = (over: Partial<FoundJob> = {}): FoundJob => ({
  id: 'f1',
  company: 'Acme',
  role: 'Backend Engineer',
  location: 'Springfield',
  workplace: null,
  url: 'https://jobs.lever.co/acme/f1',
  postedUtc: '2026-12-01T10:00:00Z',
  snippet: 'About the role.',
  foundUtc: '2026-12-02T10:00:00Z',
  match: 82,
  resume: null,
  ...over,
});

const company = (over: Partial<WatchedCompany> = {}): WatchedCompany => ({
  id: 'c1',
  name: 'Acme',
  boardLabel: 'Lever',
  location: null,
  careersUrl: 'https://jobs.lever.co/acme',
  lastCheckedUtc: '2026-12-02T10:00:00Z',
  lastError: null,
  lastJobCount: 12,
  ...over,
});

function fakeApi(jobs: FoundJob[], companies: WatchedCompany[]): Record<string, ReturnType<typeof vi.fn>> {
  return {
    found: vi.fn(async () => ({ total: jobs.length + 5, matching: jobs.length, notStated: 0, hasResume: true, resumes: ['Backend'], jobs })),
    count: vi.fn(async () => jobs.length),
    details: vi.fn(
      async (id: string): Promise<FoundJobDetails> => ({
        job: jobs.find((j) => j.id === id) ?? foundJob({ id }),
        description: 'The whole description.',
        match: { percent: 82, have: ['C#', 'Docker'], missing: ['Kafka'], why: null, resume: null, sent: false, resumes: [] },
      }),
    ),
    companies: vi.fn(async () => companies),
    getSettings: vi.fn(async () => ({ keywords: 'backend', locations: '', exclude: '', workplace: '', checkEveryHours: 6 })),
    saveSettings: vi.fn(async (s) => s),
    applied: vi.fn(async () => ({ id: 't1' })),
    add: vi.fn(async () => ({ id: 't1' })),
    skip: vi.fn(async () => ({ id: 't1' })),
    watch: vi.fn(),
    unwatch: vi.fn(async () => undefined),
    check: vi.fn(async () => ({ companies: 1, newJobs: 0, failed: 0 })),
  };
}

describe('Board', () => {
  let api: ReturnType<typeof fakeApi>;

  beforeEach(() => localStorage.clear());

  async function open(jobs: FoundJob[] = [foundJob()], companies: WatchedCompany[] = [company()]) {
    api = fakeApi(jobs, companies);
    TestBed.configureTestingModule({ imports: [Board], providers: [{ provide: SearchService, useValue: api }] });
    const fixture = TestBed.createComponent(Board);
    const board = fixture.componentInstance;
    const counts: number[] = [];
    const changed = vi.fn();
    const fit: string[] = [];
    board.countChanged.subscribe((n) => counts.push(n));
    board.jobsChanged.subscribe(changed);
    board.checkFit.subscribe((t) => fit.push(t));
    board.filterDelayMs = 5;
    fixture.detectChanges();
    await vi.waitFor(() => expect(board.loading()).toBe(false));
    fixture.detectChanges();
    const text = () => {
      fixture.detectChanges();
      return (fixture.nativeElement as HTMLElement).textContent!;
    };
    return { board, fixture, counts, changed, fit, text };
  }

  it('lists the jobs with their match, and says how many match the filter', async () => {
    const { counts, text } = await open([foundJob(), foundJob({ id: 'f2', role: 'Data Engineer', workplace: 'hybrid', match: null })]);
    expect(counts).toEqual([2]);
    expect(text()).toContain('Backend Engineer');
    expect(text()).toContain('82%');
    expect(text()).toContain('Data Engineer');
    expect(text()).toContain('Hybrid');
    expect(text()).toContain('2 of 7 jobs');
  });

  it('asks for a first website when there is none', async () => {
    const { text } = await open([], []);
    expect(text()).toContain('Choose the websites to read jobs from');
  });

  it('asks for the resume when there is none', async () => {
    const { board, text } = await open();
    expect(text()).not.toContain('Add your resume to see');
    board.hasResume.set(false);
    expect(text()).toContain('Add your resume to see how well each job matches');
  });

  it('shows the job picked with its match and what is missing', async () => {
    const { board, text } = await open();
    await board.select(board.jobs()[0]);
    expect(text()).toContain('82%');
    expect(text()).toContain('The whole description.');
    expect(text()).toContain('Not in your resume');
    expect(text()).toContain('Kafka');
  });

  it('names the resume that fits best, and shows how the others do', async () => {
    const { board, text } = await open([foundJob({ resume: 'Backend' })]);
    api['details'].mockResolvedValue({
      job: foundJob(),
      description: 'C#',
      match: { percent: 82, have: ['C#'], missing: ['Kafka'], why: null, resume: 'Backend', sent: false, resumes: [{ name: 'Backend', percent: 82 }, { name: 'Full stack', percent: 40 }] },
    });
    expect(text()).toContain('📄 Backend');
    await board.select(board.jobs()[0]);
    expect(text()).toContain('match with Backend');
    expect(text()).toContain('Full stack 40%');
    expect(text()).toContain('Not in Backend');
  });

  it('asks which resume was sent when there are several, without guessing', async () => {
    const { board, text } = await open([foundJob()]);
    board.startApply(board.jobs()[0]);
    expect(text()).not.toContain('Which resume?');
    board.resumes.set(['Backend', 'Full stack']);
    expect(text()).toContain('Which resume?');
    await board.applied(board.applying()[0]);
    expect(api['applied']).toHaveBeenLastCalledWith('f1', today(), null);

    board.startApply(foundJob({ id: 'f2' }));
    board.sentResume['f2'] = 'Full stack';
    await board.applied(board.applying()[0]);
    expect(api['applied']).toHaveBeenLastCalledWith('f2', today(), 'Full stack');
  });

  it('says why there is no match', async () => {
    const { board, text } = await open();
    api['details'].mockResolvedValue({ job: foundJob({ match: null }), description: null, match: { percent: null, have: [], missing: [], why: 'noDescription', resume: null, sent: false, resumes: [] } });
    await board.select(board.jobs()[0]);
    expect(text()).toContain('gives no description for the job');
  });

  it('after applying asks whether you did, and Yes puts the job in the tracker', async () => {
    const { board, changed, text } = await open();
    const job = board.jobs()[0];
    await board.select(job);
    board.startApply(job);
    expect(text()).toContain('Did you apply to Acme – Backend Engineer?');
    expect(api['applied']).not.toHaveBeenCalled();

    await board.applied(board.applying()[0]);
    expect(api['applied']).toHaveBeenCalledWith('f1', today(), null);
    expect(board.applying()).toEqual([]);
    expect(board.jobs()).toEqual([]);
    expect(board.selected()).toBeNull();
    expect(changed).toHaveBeenCalled();
    expect(board.note()).toEqual({ text: 'Acme – Backend Engineer is in your tracker as Applied.', jobId: 't1' });
    expect(text()).toContain('See it in the tracker');
  });

  it('still asks after a reload, and "Not yet" keeps the job on the board', async () => {
    const first = await open();
    first.board.startApply(first.board.jobs()[0]);
    TestBed.resetTestingModule();
    const { board } = await open();
    expect(board.applying().map((a) => a.id)).toEqual(['f1']);
    board.notApplied(board.applying()[0]);
    expect(board.applying()).toEqual([]);
    expect(board.jobs().length).toBe(1);
    expect(localStorage.getItem('jobTracker.applying')).toBe('[]');
  });

  it('keeps asking when saving it failed', async () => {
    const { board } = await open();
    api['applied'].mockRejectedValue(new Error('no connection'));
    board.startApply(board.jobs()[0]);
    await board.applied(board.applying()[0]);
    expect(board.error()).toContain("didn't work");
    expect(board.applying().length).toBe(1);
    expect(board.jobs().length).toBe(1);
  });

  it('saves a job for later', async () => {
    const { board } = await open();
    await board.save(board.jobs()[0]);
    expect(api['add']).toHaveBeenCalledWith('f1');
    expect(board.matching()).toBe(0);
    expect(board.total()).toBe(5);
    expect(board.note()?.text).toContain('as Wishlist');
  });

  it('skips a job only with a reason', async () => {
    const { board } = await open();
    const job = board.jobs()[0];
    board.startSkip();
    await board.skip(job, '  ');
    expect(api['skip']).not.toHaveBeenCalled();
    await board.skip(job, 'Too many office days');
    expect(api['skip']).toHaveBeenCalledWith('f1', 'Too many office days');
    expect(board.jobs()).toEqual([]);
  });

  it('hands a job to the chat to check the fit', async () => {
    const { board, fit } = await open();
    board.askFit(board.jobs()[0]);
    expect(fit[0]).toContain('Acme – Backend Engineer, https://jobs.lever.co/acme/f1');
  });

  it('starts with the filter last used', async () => {
    const { board } = await open();
    expect(api['found']).toHaveBeenCalledWith(expect.objectContaining({ keywords: 'backend' }), 'newest', PAGE);
    expect(board.hasFilter()).toBe(true);
  });

  it('filters by workplace, remembers it, and says how many postings do not say', async () => {
    const { board, fixture, text } = await open();
    api['found'].mockResolvedValue({ total: 60, matching: 3, notStated: 40, hasResume: true, resumes: ['Backend'], jobs: [foundJob({ workplace: 'hybrid' })] });
    const select = (fixture.nativeElement as HTMLElement).querySelector<HTMLSelectElement>('select[name=workplace]')!;
    expect([...select.options].map((o) => o.text)).toEqual(['All', 'On-site', 'Hybrid', 'Remote', 'Not stated']);
    select.value = 'hybrid';
    select.dispatchEvent(new Event('change'));
    await vi.waitFor(() => expect(board.notStated()).toBe(40));
    expect(api['found']).toHaveBeenLastCalledWith(expect.objectContaining({ workplace: 'hybrid' }), 'newest', PAGE);
    expect(api['saveSettings']).toHaveBeenLastCalledWith(expect.objectContaining({ workplace: 'hybrid' }));
    expect(text()).toContain("40 more don't say");
    await board.showNotStated();
    expect(api['found']).toHaveBeenLastCalledWith(expect.objectContaining({ workplace: 'notStated' }), 'newest', PAGE);
  });

  it('filters by several companies, and unticking them all shows every company', async () => {
    const { board, fixture, text } = await open([foundJob()], [company(), company({ id: 'c2', name: 'Globex' }), company({ id: 'c3', name: 'Initech' })]);
    const list = (fixture.nativeElement as HTMLElement).querySelector<HTMLDetailsElement>('details.pick')!;
    const picked = () => {
      text();
      return list.querySelector('summary')!.textContent;
    };
    const lastAsked = () => api['found'].mock.lastCall![0].companyIds;
    const tick = async (at: number, expected: string[]) => {
      list.querySelectorAll<HTMLInputElement>('input[type=checkbox]')[at].click();
      await vi.waitFor(() => expect(lastAsked()).toEqual(expected));
    };
    expect(picked()).toBe('All');
    list.open = true;
    await tick(0, ['c1']);
    expect(picked()).toBe('Acme');
    await tick(2, ['c1', 'c3']);
    expect(picked()).toBe('2 companies');
    expect(list.open).toBe(true);

    // A company that is no longer watched leaves the filter.
    await board.companiesChanged([company({ id: 'c2', name: 'Globex' }), company({ id: 'c3', name: 'Initech' })]);
    expect(lastAsked()).toEqual(['c3']);
    expect(picked()).toBe('Initech');
    await tick(1, []);
    expect(picked()).toBe('All');

    document.body.click();
    expect(list.open).toBe(false);
  });

  it('sorts by best match and remembers it', async () => {
    const { board } = await open();
    await board.setSort('match');
    expect(api['found']).toHaveBeenLastCalledWith(expect.anything(), 'match', PAGE);
    TestBed.resetTestingModule();
    expect((await open()).board.sort()).toBe('match');
  });

  it('filters once the typing stops, and remembers the filter without reading the websites', async () => {
    const { board } = await open();
    api['found'].mockClear();
    board.filter.locations = 'Spring';
    board.filterChanged();
    board.filter.locations = 'Springfield';
    board.filterChanged();
    await vi.waitFor(() => expect(api['found']).toHaveBeenCalled());
    expect(api['found']).toHaveBeenCalledTimes(1);
    expect(api['found']).toHaveBeenCalledWith(expect.objectContaining({ locations: 'Springfield' }), 'newest', PAGE);
    expect(api['saveSettings']).toHaveBeenCalledWith({ keywords: 'backend', locations: 'Springfield', exclude: '', workplace: '', checkEveryHours: 6 });
    expect(api['check']).not.toHaveBeenCalled();
  });

  it('remembers a filter typed just before leaving', async () => {
    const { board, fixture } = await open();
    board.filterDelayMs = 10_000;
    board.filter.exclude = 'intern';
    board.filterChanged();
    fixture.destroy();
    expect(api['saveSettings']).toHaveBeenCalledWith(expect.objectContaining({ exclude: 'intern' }));
  });

  it('leaving while the jobs load is fine', async () => {
    const { board, fixture, counts } = await open();
    const loading = board.applyFilter();
    fixture.destroy();
    await loading;
    expect(counts).toEqual([1]);
    expect(board.error()).toBeNull();
  });

  it('ignores a slow answer to an older filter', async () => {
    const { board } = await open();
    let answerOld!: (v: unknown) => void;
    api['found'].mockReturnValueOnce(new Promise((done) => (answerOld = done)));
    const old = board.applyFilter();
    await vi.waitFor(() => expect(api['found']).toHaveBeenCalledTimes(2));
    api['found'].mockResolvedValueOnce({ total: 6, matching: 1, notStated: 0, hasResume: true, resumes: ['Backend'], jobs: [foundJob({ id: 'new' })] });
    await board.applyFilter();
    answerOld({ total: 6, matching: 1, notStated: 0, hasResume: true, resumes: ['Backend'], jobs: [foundJob({ id: 'old' })] });
    await old;
    expect(board.jobs().map((j) => j.id)).toEqual(['new']);
  });

  it('clears the filter, and shows more jobs when asked', async () => {
    const { board } = await open();
    await board.clearFilter();
    expect(board.hasFilter()).toBe(false);
    await board.showMore();
    expect(api['found']).toHaveBeenLastCalledWith(expect.objectContaining({ keywords: '' }), 'newest', PAGE * 2);
  });
});

describe('Companies (Websites)', () => {
  let api: ReturnType<typeof fakeApi>;

  async function open(companies: WatchedCompany[] = []) {
    api = fakeApi([], companies);
    TestBed.configureTestingModule({ imports: [Companies], providers: [{ provide: SearchService, useValue: api }] });
    const fixture = TestBed.createComponent(Companies);
    fixture.componentRef.setInput('companies', companies);
    const changed: string[][] = [];
    fixture.componentInstance.changed.subscribe((list) => changed.push(list.map((c) => c.name)));
    fixture.detectChanges();
    await fixture.whenStable();
    return { dialog: fixture.componentInstance, changed };
  }

  it('adds a company from a link', async () => {
    const { dialog, changed } = await open([company({ id: 'c2', name: 'Zeta' })]);
    api['watch'].mockResolvedValue({ company: company(), newJobs: 1 });
    dialog.link = ' https://jobs.lever.co/acme ';
    await dialog.watch();
    expect(api['watch']).toHaveBeenCalledWith('https://jobs.lever.co/acme');
    expect(changed).toEqual([['Acme', 'Zeta']]);
    expect(dialog.note()).toContain('12 open jobs, 1 of them not in your tracker yet');
  });

  it("says why a link can't be read", async () => {
    const { dialog } = await open();
    api['watch'].mockRejectedValue(
      new HttpErrorResponse({ status: 400, error: { detail: "This careers page doesn't use a job board Job Tracker can read." } }),
    );
    dialog.link = 'https://acme.example/careers';
    await dialog.watch();
    expect(dialog.error()).toContain("doesn't use a job board");
    expect(dialog.link).toBe('https://acme.example/careers');
  });
});

describe('today', () => {
  it("is the day on the user's clock", () => expect(today(new Date(2026, 0, 5, 23, 59))).toBe('2026-01-05'));
});
