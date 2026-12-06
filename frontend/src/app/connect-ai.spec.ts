import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { AGENTS, ConnectAi } from './connect-ai';

const ZIP = {
  inContainer: false,
  canSetup: true,
  programPath: 'C:\\Apps\\JobTracker\\JobTracker.exe',
  programArgs: ['mcp'],
  operatingSystem: 'windows',
};
const DOCKER = { inContainer: true, canSetup: false, programPath: null, programArgs: [], operatingSystem: 'linux' };

describe('ConnectAi', () => {
  async function open(info: object, agentId: string): Promise<ConnectAi> {
    localStorage.setItem('jobTracker.aiAgent', agentId);
    TestBed.configureTestingModule({
      imports: [ConnectAi],
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    const component = TestBed.createComponent(ConnectAi).componentInstance;
    const loading = component.ngOnInit();
    TestBed.inject(HttpTestingController).expectOne('/api/ai/connect').flush(info);
    await loading;
    return component;
  }

  afterEach(() => localStorage.clear());

  it('has no message to paste for Claude Desktop, which cannot change its own settings', async () => {
    const c = await open(ZIP, 'claude-desktop');
    expect(c.askMessage()).toBeNull();
  });

  it('gives agents the address, the setup command and a by-hand fallback', async () => {
    const c = await open(ZIP, 'claude-code');
    const msg = c.askMessage()!;
    const url = c.ctx().url;
    expect(msg).toContain(`MCP server is at ${url}`);
    expect(msg).toContain('"C:\\Apps\\JobTracker\\JobTracker.exe" setup claude-code');
    expect(msg).toContain(`If that doesn't work, run: claude mcp add --transport http --scope user job-tracker ${url}`);
    expect(msg).toContain('restart you');
  });

  it('in Docker, gives only the by-hand steps', async () => {
    const c = await open(DOCKER, 'cursor');
    const msg = c.askMessage()!;
    expect(msg).not.toContain('setup cursor');
    expect(msg).toContain('Add it to ~/.cursor/mcp.json');
    expect(c.canSetup()).toBe(false);
  });

  it('adds --url to the setup command when the tracker is not on the default address', async () => {
    const c = await open(ZIP, 'cursor');
    const expected = c.ctx().url === 'http://localhost:5100/mcp' ? '' : ` --url=${c.ctx().url}`;
    expect(c.setupCommand()).toBe(`"C:\\Apps\\JobTracker\\JobTracker.exe" setup cursor${expected}`);
  });

  it('every app except Claude Desktop can be asked to set itself up', () => {
    expect(AGENTS.filter((a) => !a.selfSetup).map((a) => a.id)).toEqual(['claude-desktop']);
  });

  it('drops "Or by hand:" when there is no Set it up for me button', async () => {
    const c = await open(DOCKER, 'claude-code');
    expect(c.steps()[0].text.startsWith('Run this once')).toBe(true);
  });
});
