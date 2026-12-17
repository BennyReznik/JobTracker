/** How well a job matches the resume, worked out by the server (Search/JobMatcher.cs). */
export interface JobMatch {
  percent: number | null;
  have: string[];
  missing: string[];
  /** Why there is no percentage. */
  why: 'noResume' | 'noDescription' | 'fewSkills' | null;
}

/** The percentages of the tracked jobs that have one, by job id, and how many postings are still being read. */
export interface JobMatches {
  matches: Record<string, number>;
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
