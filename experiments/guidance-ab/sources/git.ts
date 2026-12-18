/**
 * Reads what a branch head changed against its default branch, from whichever repo holds both.
 */
import { execFileSync } from 'node:child_process'
import { existsSync } from 'node:fs'

/**
 * @param repos git dirs to try in order, bare or not; a path that does not exist is skipped
 * @returns paths changed since the merge base, or null when no repo has both commits
 */
export function changedFiles(repos: string[], head: string, baseRef: string): string[] | null {
  for (const repo of repos.filter((path) => existsSync(path))) {
    const base = gitOrNull(repo, 'merge-base', head, baseRef)
    if (base == null) continue
    const diff = gitOrNull(repo, 'diff', '--name-only', base, head)
    if (diff != null) return diff.split('\n').filter(Boolean)
  }
  return null
}

/**
 * Runs git, answering null when git exits non-zero, which here means the repo lacks a commit or ref.
 */
function gitOrNull(repo: string, ...args: string[]) {
  try {
    return execFileSync('git', ['-C', repo, ...args], { encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'] }).trim()
  } catch (error) {
    if (typeof (error as { status?: unknown }).status === 'number') return null
    throw error
  }
}
