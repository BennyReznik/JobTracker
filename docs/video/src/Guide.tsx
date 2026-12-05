import { loadFont } from '@remotion/google-fonts/Inter';
import {
  AbsoluteFill,
  interpolate,
  OffthreadVideo,
  Series,
  spring,
  staticFile,
  useCurrentFrame,
  useVideoConfig,
} from 'remotion';

const { fontFamily } = loadFont('normal', { weights: ['400', '600', '800'], subsets: ['latin'] });

export type Clip = { name: string; start: number; end: number; marks?: Record<string, number> };
export type GuideProps = { clips: Clip[] };

// What each recorded clip shows. Order here is the order in the video.
const CAPTIONS: Record<string, { title: string; text: string }> = {
  overview: {
    title: 'See all your applications',
    text: 'Click a status tile to filter. Search covers company, role, location and notes.',
  },
  add: {
    title: 'Add a job',
    text: 'Company, role, status, next step, commute times and notes.',
  },
  update: {
    title: 'Keep it up to date',
    text: 'Open a job to change its status or set the next step and its date.',
  },
  commute: {
    title: 'Know when you would arrive',
    text: 'Set when you leave home. Each job shows arrival times by car and public transport.',
  },
  connect: {
    title: 'Connect your AI app in one click',
    text: 'Choose Claude, Cursor, VS Code and more, then click Set it up for me. No API key needed.',
  },
  resume: {
    title: 'Add your resume',
    text: 'In Your profile, upload a PDF or Word file, or paste the text. It stays on your computer.',
  },
  use: {
    title: 'Then just paste a job',
    text: 'Copy a job link or description, paste it into your AI app, and it fills in the tracker for you.',
  },
  fit: {
    title: 'Ask "Should I apply?"',
    text: 'Your AI app checks the job against your resume, then offers to draft a cover letter.',
  },
};

const INTRO = 4;
const START = 9;
const OUTRO = 5;
const REPO = 'github.com/BennyReznik/JobTracker';

const clipFrames = (c: Clip, fps: number) => Math.max(fps, Math.floor((c.end - c.start) * fps) - 3);

export const totalFrames = (clips: Clip[], fps: number) =>
  (INTRO + START + OUTRO) * fps + clips.reduce((n, c) => n + clipFrames(c, fps), 0);

const BG = 'radial-gradient(circle at 20% 10%, #1e3a5f 0%, #0d1117 55%, #0a0d12 100%)';
const ACCENT = '#4f8cff';

/** Fades a scene in at the start and out at the end. */
const Fade: React.FC<{ children: React.ReactNode }> = ({ children }) => {
  const frame = useCurrentFrame();
  const { durationInFrames } = useVideoConfig();
  const opacity = interpolate(frame, [0, 10, durationInFrames - 10, durationInFrames], [0, 1, 1, 0], {
    extrapolateLeft: 'clamp',
    extrapolateRight: 'clamp',
  });
  return <AbsoluteFill style={{ opacity }}>{children}</AbsoluteFill>;
};

const Rise: React.FC<{ delay?: number; children: React.ReactNode; style?: React.CSSProperties }> = ({
  delay = 0,
  children,
  style,
}) => {
  const frame = useCurrentFrame();
  const { fps } = useVideoConfig();
  const p = spring({ frame: frame - delay, fps, config: { damping: 200 } });
  return (
    <div style={{ opacity: p, transform: `translateY(${(1 - p) * 24}px)`, ...style }}>{children}</div>
  );
};

const Intro: React.FC = () => (
  <Fade>
    <AbsoluteFill style={{ background: BG, justifyContent: 'center', alignItems: 'center', color: 'white', fontFamily }}>
      <Rise>
        <div style={{ fontSize: 30, color: ACCENT, fontWeight: 600, textAlign: 'center' }}>Video guide</div>
      </Rise>
      <Rise delay={6}>
        <div style={{ fontSize: 84, fontWeight: 800, marginTop: 8 }}>Job Search Tracker</div>
      </Rise>
      <Rise delay={14}>
        <div style={{ fontSize: 30, opacity: 0.8, marginTop: 16, textAlign: 'center' }}>
          Every application in one place. Free, and it runs on your own computer.
        </div>
      </Rise>
    </AbsoluteFill>
  </Fade>
);

const steps = [
  ['Download', 'Get JobTracker for Windows, macOS or Linux from the Releases page on GitHub.'],
  ['Unzip and run', 'Open the folder and start JobTracker. Nothing else to install.'],
  ['Use it in your browser', 'It opens http://localhost:5100. Your jobs are saved in the data folder next to the program.'],
];

const GetStarted: React.FC = () => (
  <Fade>
    <AbsoluteFill style={{ background: BG, padding: '70px 110px', color: 'white', fontFamily }}>
      <Rise>
        <div style={{ fontSize: 56, fontWeight: 800 }}>Get started in a minute</div>
      </Rise>
      <div style={{ marginTop: 40, display: 'flex', flexDirection: 'column', gap: 26 }}>
        {steps.map(([title, text], i) => (
          <Rise key={title} delay={12 + i * 18}>
            <div style={{ display: 'flex', gap: 26, alignItems: 'flex-start' }}>
              <div
                style={{
                  width: 58, height: 58, borderRadius: 29, background: ACCENT, flexShrink: 0,
                  display: 'flex', alignItems: 'center', justifyContent: 'center', fontSize: 30, fontWeight: 800,
                }}
              >
                {i + 1}
              </div>
              <div>
                <div style={{ fontSize: 34, fontWeight: 600 }}>{title}</div>
                <div style={{ fontSize: 25, opacity: 0.8, marginTop: 4 }}>{text}</div>
              </div>
            </div>
          </Rise>
        ))}
      </div>
    </AbsoluteFill>
  </Fade>
);

const SCALE = 0.8;

const ClipScene: React.FC<{ clip: Clip; index: number }> = ({ clip, index }) => {
  const { fps } = useVideoConfig();
  const caption = CAPTIONS[clip.name] ?? { title: clip.name, text: '' };
  return (
    <Fade>
      <AbsoluteFill style={{ background: BG, color: 'white', fontFamily }}>
        <div style={{ position: 'absolute', left: 128, right: 128, top: 22, display: 'flex', gap: 18, alignItems: 'center' }}>
          <div
            style={{
              width: 44, height: 44, borderRadius: 22, background: ACCENT, flexShrink: 0,
              display: 'flex', alignItems: 'center', justifyContent: 'center', fontSize: 24, fontWeight: 800,
            }}
          >
            {index + 1}
          </div>
          <div>
            <div style={{ fontSize: 30, fontWeight: 800, lineHeight: 1.1 }}>{caption.title}</div>
            <div style={{ fontSize: 19, opacity: 0.8, marginTop: 3 }}>{caption.text}</div>
          </div>
        </div>
        {CHATS[clip.name] ? (
          <>
            <ChatPanel msgs={CHATS[clip.name]((k, fallback) => clip.marks?.[k] ?? fallback)} />
            <AppWindow clip={clip} scale={0.6} left={470} top={150} />
          </>
        ) : (
          <AppWindow clip={clip} scale={SCALE} left={(1280 - 1280 * SCALE) / 2} top={100} />
        )}
      </AbsoluteFill>
    </Fade>
  );
};

/** A recorded clip inside a simple browser window. */
const AppWindow: React.FC<{ clip: Clip; scale: number; left: number; top: number }> = ({ clip, scale, left, top }) => {
  const { fps } = useVideoConfig();
  return (
    <div
      style={{
        position: 'absolute', left, top, width: 1280 * scale, borderRadius: 12, overflow: 'hidden',
        boxShadow: '0 20px 60px rgba(0,0,0,0.55)', border: '1px solid rgba(255,255,255,0.12)',
      }}
    >
      <div style={{ height: 30, background: '#20252e', display: 'flex', alignItems: 'center', gap: 7, padding: '0 12px' }}>
        {['#ff5f57', '#febc2e', '#28c840'].map((c) => (
          <div key={c} style={{ width: 11, height: 11, borderRadius: 6, background: c }} />
        ))}
        <div
          style={{
            marginLeft: 14, flex: 1, height: 20, borderRadius: 6, background: '#151920',
            fontSize: 13, color: '#9aa4b2', display: 'flex', alignItems: 'center', paddingLeft: 10,
          }}
        >
          localhost:5100
        </div>
      </div>
      <OffthreadVideo
        src={staticFile(`clips/${clip.name}.webm`)}
        startFrom={Math.round(clip.start * fps)}
        muted
        style={{ width: 1280 * scale, height: 720 * scale, display: 'block' }}
      />
    </div>
  );
};

// ---------- the example chat (an illustration, not any real app's look) ----------

type Msg = { from: 'you' | 'ai'; at: number; label?: string; text: string; bold?: string };

const ChatBubble: React.FC<{ msg: Msg; frame: number }> = ({ msg, frame }) => {
  const { fps } = useVideoConfig();
  const p = spring({ frame: frame - msg.at * fps, fps, config: { damping: 200 } });
  const you = msg.from === 'you';
  return (
    <div
      style={{
        alignSelf: you ? 'flex-end' : 'flex-start', maxWidth: '88%', opacity: p,
        transform: `translateY(${(1 - p) * 16}px)`, marginTop: 12,
      }}
    >
      {msg.label && (
        <div style={{ fontSize: 13, color: '#9cc0ff', marginBottom: 4, textAlign: you ? 'right' : 'left' }}>{msg.label}</div>
      )}
      <div
        style={{
          padding: '10px 14px', borderRadius: 14, fontSize: 16, lineHeight: 1.35,
          background: you ? ACCENT : '#262c37', color: 'white',
          borderBottomRightRadius: you ? 4 : 14, borderBottomLeftRadius: you ? 14 : 4,
          wordBreak: 'break-word',
        }}
      >
        {msg.bold && <b>{msg.bold}</b>}
        {msg.text}
      </div>
    </div>
  );
};

const Typing: React.FC<{ frame: number }> = ({ frame }) => (
  <div style={{ alignSelf: 'flex-start', marginTop: 12, padding: '12px 16px', borderRadius: 14, background: '#262c37', display: 'flex', gap: 6 }}>
    {[0, 1, 2].map((i) => (
      <div
        key={i}
        style={{
          width: 8, height: 8, borderRadius: 4, background: '#9aa4b2',
          opacity: 0.35 + 0.65 * Math.abs(Math.sin((frame / 8) + i * 0.9)),
        }}
      />
    ))}
  </div>
);

type Mark = (k: string, fallback: number) => number;

/** The example chat for each scene that has one, timed by the marks recorded with the clip. */
const CHATS: Record<string, (m: Mark) => Msg[]> = {
  use: (m) => [
    {
      from: 'you', at: m('u1', 0.5), label: 'Pasted a job link',
      text: 'Add this job to my tracker: careers.proseware.example/jobs/backend-engineer',
    },
    {
      from: 'ai', at: m('a1', 4), bold: 'Added Proseware – Backend Engineer. ',
      text: 'Tel Aviv, commute times from home, and the key requirements in the notes.',
    },
    {
      from: 'you', at: m('u2', 9.5), label: 'Pasted a job description',
      text: '"Fourth Coffee is hiring a Senior .NET Developer in Haifa. Hybrid, 2 days in the office. 6+ years of C# and SQL Server…" Add this one too.',
    },
    {
      from: 'ai', at: m('a2', 13), bold: 'Added Fourth Coffee – Senior .NET Developer. ',
      text: 'Haifa, 2 office days. It matches your C# experience.',
    },
  ],
  fit: (m) => [
    {
      from: 'you', at: m('u1', 0.5), label: 'Pasted a job link',
      text: 'Should I apply? relecloud.example/careers/senior-backend',
    },
    {
      from: 'ai', at: m('a1', 4), bold: 'Good fit. ',
      text: "Your 8 years of C# and .NET on AWS match the core of the role. Gap: they want Kafka, which isn't on your resume. Haifa, 2 office days. Apply with your resume only, draft a cover letter, or skip?",
    },
    { from: 'you', at: m('u2', 11), text: 'Draft a cover letter' },
    {
      from: 'ai', at: m('a2', 14), bold: "Here's a draft: ",
      text: '"I build C# and .NET services on AWS that handle 2 million orders a day, and I moved 14 services to Kubernetes…" I noted it on the job.',
    },
    { from: 'you', at: m('u3', 19), text: 'Sent it, thanks!' },
    { from: 'ai', at: m('a3', 22), bold: 'Marked Relecloud as applied today. ', text: 'Good luck!' },
  ],
};

const ChatPanel: React.FC<{ msgs: Msg[] }> = ({ msgs }) => {
  const frame = useCurrentFrame();
  const { fps } = useVideoConfig();
  const t = frame / fps;
  const shown = msgs.filter((x) => t >= x.at);
  const last = shown[shown.length - 1];
  const thinking = last?.from === 'you' && t > last.at + 0.6;
  return (
    <div
      style={{
        position: 'absolute', left: 40, top: 150, width: 400, height: 462, borderRadius: 12,
        background: '#161b22', border: '1px solid rgba(255,255,255,0.12)', boxShadow: '0 20px 60px rgba(0,0,0,0.55)',
        display: 'flex', flexDirection: 'column', overflow: 'hidden',
      }}
    >
      <div style={{ padding: '10px 16px', background: '#20252e', borderBottom: '1px solid rgba(255,255,255,0.08)' }}>
        <div style={{ fontSize: 16, fontWeight: 600 }}>Your AI app</div>
        <div style={{ fontSize: 12, color: '#9aa4b2' }}>Example chat · Claude, Cursor, VS Code and others</div>
      </div>
      <div style={{ flex: 1, padding: '4px 14px 14px', display: 'flex', flexDirection: 'column', justifyContent: 'flex-end', overflow: 'hidden' }}>
        {shown.map((msg, i) => (
          <ChatBubble key={i} msg={msg} frame={frame} />
        ))}
        {thinking && <Typing frame={frame} />}
      </div>
    </div>
  );
};

const Outro: React.FC = () => (
  <Fade>
    <AbsoluteFill style={{ background: BG, justifyContent: 'center', alignItems: 'center', color: 'white', fontFamily }}>
      <Rise>
        <div style={{ fontSize: 62, fontWeight: 800 }}>Your job search, organized</div>
      </Rise>
      <Rise delay={10}>
        <div style={{ fontSize: 28, opacity: 0.8, marginTop: 18, textAlign: 'center' }}>
          Your data stays on your computer.
        </div>
      </Rise>
      <Rise delay={20}>
        <div
          style={{
            marginTop: 36, fontSize: 30, fontWeight: 600, padding: '14px 28px', borderRadius: 12,
            background: 'rgba(79,140,255,0.15)', border: `2px solid ${ACCENT}`,
          }}
        >
          {REPO}
        </div>
      </Rise>
    </AbsoluteFill>
  </Fade>
);

export const Guide: React.FC<GuideProps> = ({ clips }) => {
  const { fps } = useVideoConfig();
  const ordered = Object.keys(CAPTIONS)
    .map((name) => clips.find((c) => c.name === name))
    .filter((c): c is Clip => !!c);
  return (
    <Series>
      <Series.Sequence durationInFrames={INTRO * fps}>
        <Intro />
      </Series.Sequence>
      <Series.Sequence durationInFrames={START * fps}>
        <GetStarted />
      </Series.Sequence>
      {ordered.map((clip, i) => (
        <Series.Sequence key={clip.name} durationInFrames={clipFrames(clip, fps)}>
          <ClipScene clip={clip} index={i} />
        </Series.Sequence>
      ))}
      <Series.Sequence durationInFrames={OUTRO * fps}>
        <Outro />
      </Series.Sequence>
    </Series>
  );
};
