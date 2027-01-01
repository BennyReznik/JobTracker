/** How well a job matches the resume that fits it best, or the one sent; worked out by the server (Search/JobMatcher.cs). */
export interface JobMatch {
  percent: number | null;
  have: string[];
  missing: string[];
  /** Why there is no percentage. */
  why: 'noResume' | 'noDescription' | 'fewSkills' | null;
  /** Which resume this is about; null when there is only one. */
  resume: string | null;
  /** It's the resume the job says was sent, not necessarily the best one. */
  sent: boolean;
  /** The percentage of each resume, best first; empty when there is only one. */
  resumes: { name: string; percent: number }[];
}

/** For a card: the percentage, and whose it is when there are several resumes. */
export interface CardMatch {
  percent: number;
  resume: string | null;
}

/** The percentages of the tracked jobs that have one, by job id, and how many postings are still being read. */
export interface JobMatches {
  matches: Record<string, CardMatch>;
  reading: number;
}

/** A tracked job's posting and its match. linkFailed: the job's link gave no posting. */
export interface JobPosting {
  text: string | null;
  linkFailed: boolean;
  match: JobMatch;
}

/** A strong, partial or weak match: the classes that colour it (styles.css). */
export function matchLevel(percent: number): 'match-high' | 'match-mid' | 'match-low' {
  return percent >= 60 ? 'match-high' : percent >= 35 ? 'match-mid' : 'match-low';
}
