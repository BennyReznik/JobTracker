import { CalculateMetadataFunction, Composition, staticFile } from 'remotion';
import { Guide, GuideProps, totalFrames } from './Guide';

export const FPS = 30;

// The clips' lengths come from public/clips.json, written by scripts/record.mjs.
const calculateMetadata: CalculateMetadataFunction<GuideProps> = async () => {
  const clips = await fetch(staticFile('clips.json')).then((r) => r.json());
  return { durationInFrames: totalFrames(clips, FPS), props: { clips } };
};

export const RemotionRoot: React.FC = () => (
  <Composition
    id="Guide"
    component={Guide}
    fps={FPS}
    width={1280}
    height={720}
    durationInFrames={FPS * 60}
    defaultProps={{ clips: [] }}
    calculateMetadata={calculateMetadata}
  />
);
