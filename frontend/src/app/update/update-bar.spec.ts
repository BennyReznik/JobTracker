import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { Update } from '../jobs/job.model';
import { UpdateBar } from './update-bar';
import { UpdateService, UpdateStatus } from './update.service';

describe('UpdateBar', () => {
  const update: Update = {
    version: '1.8.0',
    url: 'https://github.com/BennyReznik/JobTracker/releases/tag/v1.8.0',
    current: '1.7.0',
    download: 'https://github.com/BennyReznik/JobTracker/releases/download/v1.8.0/JobTracker-win-x64.zip',
    canInstall: true,
  };

  /** The program's answers: the statuses in order (null once it has stopped), then the versions that answer. */
  function start(statuses: (UpdateStatus | null)[], versions: (string | null)[] = [], install = vi.fn(async () => undefined)) {
    const api = {
      install,
      status: vi.fn(async () => (statuses.length > 1 ? statuses.shift()! : statuses[0])),
      runningVersion: vi.fn(async () => (versions.length > 1 ? versions.shift()! : (versions[0] ?? null))),
    };
    TestBed.configureTestingModule({ imports: [UpdateBar], providers: [{ provide: UpdateService, useValue: api }] });
    const fixture = TestBed.createComponent(UpdateBar);
    fixture.componentRef.setInput('update', update);
    const bar = fixture.componentInstance;
    bar.pollMs = 1;
    bar.waitForNewMs = 200;
    bar.reload = vi.fn();
    const updating: boolean[] = [];
    bar.updating.subscribe((u) => updating.push(u));
    fixture.detectChanges();
    return { bar, api, updating, fixture };
  }

  it('offers Update now when the program can install it', () => {
    const { fixture } = start([{ state: 'idle', percent: 0 }]);
    const text = (fixture.nativeElement as HTMLElement).textContent!;
    expect(text).toContain('Job Tracker 1.8.0 is out (you have 1.7.0)');
    expect(text).toContain('Update now');
    expect(text).not.toContain('Download it yourself');
  });

  it('only links to the download when it cannot be installed from the page', () => {
    TestBed.configureTestingModule({ imports: [UpdateBar], providers: [{ provide: UpdateService, useValue: {} }] });
    const fixture = TestBed.createComponent(UpdateBar);
    fixture.componentRef.setInput('update', { ...update, canInstall: false });
    fixture.detectChanges();
    const el = fixture.nativeElement as HTMLElement;
    expect(el.textContent).not.toContain('Update now');
    expect(el.querySelector('a')?.getAttribute('href')).toBe(update.download);
  });

  it('downloads, then reloads into the new version once it answers', async () => {
    const { bar, updating } = start(
      [{ state: 'downloading', percent: 40 }, { state: 'checking', percent: 100 }, { state: 'starting', percent: 100, folder: 'C:\\Apps\\JobTracker-1.8.0' }],
      [null, '1.7.0', '1.8.0'],
    );
    await bar.updateNow();
    expect(bar.reload).toHaveBeenCalled();
    expect(updating).toEqual([true]);
  });

  it('says why it failed and offers to try again', async () => {
    const { bar, updating, fixture } = start([{ state: 'failed', percent: 0, error: "The download doesn't match the release's SHA-256" }]);
    await bar.updateNow();
    fixture.detectChanges();
    expect(bar.message()).toContain('SHA-256');
    expect(bar.failed()).toBe(true);
    expect(updating).toEqual([true, false]);
    const text = (fixture.nativeElement as HTMLElement).textContent!;
    expect(text).toContain('Try again');
    expect(text).toContain('Download it yourself');
  });

  it("shows the program's reason when it refuses to start", async () => {
    const refuse = vi.fn(async () => {
      throw new HttpErrorResponse({ status: 409, error: { error: 'An update is already going.' } });
    });
    const { bar } = start([], [], refuse);
    await bar.updateNow();
    expect(bar.message()).toBe('An update is already going.');
  });

  it('says where to start it when the new version does not answer', async () => {
    const { bar } = start([{ state: 'starting', percent: 100, folder: 'C:\\Apps\\JobTracker-1.8.0' }], [null]);
    await bar.updateNow();
    expect(bar.reload).not.toHaveBeenCalled();
    expect(bar.message()).toContain('Start it from C:\\Apps\\JobTracker-1.8.0');
  });
});
