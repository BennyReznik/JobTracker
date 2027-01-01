import { HttpErrorResponse } from '@angular/common/http';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Resume } from '../jobs/job.model';
import { JobService } from '../jobs/job.service';
import { resume } from '../jobs/testing';
import { Profile } from './profile';

describe('Profile', () => {
  let api: Record<'getProfile' | 'saveProfile' | 'getResumes' | 'uploadResume' | 'addResume' | 'updateResume' | 'deleteResume', ReturnType<typeof vi.fn>>;
  let fixture: ComponentFixture<Profile>;

  async function open(...resumes: Resume[]): Promise<Profile> {
    api = {
      getProfile: vi.fn(async () => 'I live in Springfield.'),
      saveProfile: vi.fn(async () => undefined),
      getResumes: vi.fn(async () => resumes),
      uploadResume: vi.fn(),
      addResume: vi.fn(),
      updateResume: vi.fn(),
      deleteResume: vi.fn(async () => undefined),
    };
    TestBed.configureTestingModule({ imports: [Profile], providers: [{ provide: JobService, useValue: api }] });
    fixture = TestBed.createComponent(Profile);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    return fixture.componentInstance;
  }

  const text = () => {
    fixture.detectChanges();
    return (fixture.nativeElement as HTMLElement).textContent ?? '';
  };

  const fileEvent = (name: string) => {
    const input = document.createElement('input');
    Object.defineProperty(input, 'files', { value: [new File(['x'], name)] });
    return { target: input } as unknown as Event;
  };

  it('loads about-you and every resume', async () => {
    const p = await open(resume('Backend'), resume('Full stack'));
    expect(p.about).toBe('I live in Springfield.');
    expect(text()).toContain('Backend.pdf · 300 words');
    expect(text()).toContain('Full stack.pdf');
    expect(text()).toContain('Add another resume');
  });

  it("shows the server's reason when a file can't be read", async () => {
    const p = await open();
    api.uploadResume.mockRejectedValueOnce(new HttpErrorResponse({ status: 400, error: { detail: "Old Word files (.doc) can't be read." } }));
    await p.upload(fileEvent('cv.doc'));
    expect(p.error()).toBe("Old Word files (.doc) can't be read.");
    expect(p.busy()).toBe(false);
    expect(p.resumes()).toEqual([]);
  });

  it('adds an uploaded file next to the others and shows its text', async () => {
    const p = await open(resume('Backend'));
    api.uploadResume.mockResolvedValueOnce(resume('Full stack', { text: 'Dana Example' }));
    await p.upload(fileEvent('Full stack.pdf'));
    expect(api.uploadResume).toHaveBeenCalledWith(expect.any(File), undefined);
    expect(p.resumes().map((r) => r.name)).toEqual(['Backend', 'Full stack']);
    expect(text()).toContain('Dana Example');
  });

  it('replaces the file of one resume', async () => {
    const p = await open(resume('Backend'), resume('Full stack'));
    api.uploadResume.mockResolvedValueOnce(resume('Backend', { fileName: 'new.pdf' }));
    await p.upload(fileEvent('new.pdf'), p.resumes()[0]);
    expect(api.uploadResume).toHaveBeenCalledWith(expect.any(File), 'backend');
    expect(p.resumes().map((r) => r.fileName)).toEqual(['new.pdf', 'Full stack.pdf']);
  });

  it('changes the name and the text, and keeps the draft when the name is taken', async () => {
    const p = await open(resume('Backend'), resume('Full stack'));
    p.startEdit(p.resumes()[0]);
    expect(p.draft).toBe('Backend developer');
    p.draftName = ' Full stack ';
    api.updateResume.mockRejectedValueOnce(new HttpErrorResponse({ status: 400, error: { detail: 'There is already a resume called "Full stack".' } }));
    await p.saveDraft();
    expect(p.error()).toContain('already');
    expect(p.editing()).toBe('backend');

    p.draftName = 'Platform';
    api.updateResume.mockResolvedValueOnce(resume('Platform', { id: 'backend' }));
    await p.saveDraft();
    expect(api.updateResume).toHaveBeenLastCalledWith('backend', 'Platform', 'Backend developer');
    expect(p.resumes().map((r) => r.name)).toEqual(['Platform', 'Full stack']);
    expect(p.editing()).toBeNull();
  });

  it('adds pasted text under the name given', async () => {
    const p = await open();
    p.paste();
    p.draftName = 'Backend';
    p.draft = 'C# developer';
    api.addResume.mockResolvedValueOnce(resume('Backend'));
    await p.saveDraft();
    expect(api.addResume).toHaveBeenCalledWith('Backend', 'C# developer');
    expect(p.resumes().length).toBe(1);
  });

  it('removes a resume only after confirming', async () => {
    const p = await open(resume('Backend'), resume('Full stack'));
    vi.spyOn(window, 'confirm').mockReturnValueOnce(false);
    await p.remove(p.resumes()[0]);
    expect(api.deleteResume).not.toHaveBeenCalled();

    vi.spyOn(window, 'confirm').mockReturnValueOnce(true);
    await p.remove(p.resumes()[0]);
    expect(api.deleteResume).toHaveBeenCalledWith('backend');
    expect(p.resumes().map((r) => r.name)).toEqual(['Full stack']);
  });
});
