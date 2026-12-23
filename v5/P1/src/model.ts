export type Lines = (string | (string | null)[])[]
export type FileRow = {
  path: string
  status: string
  lines: Lines
  branch: string
  count: number
}
export type Commit = {
  t: string
  id: string
  author: string
  date: string
  branch: string
  files: FileRow[]
}
export type Project = {
  name: string
  current: string
  branches: string[]
  rows: (branch: string, incoming?: boolean, outgoing?: boolean) => Commit[]
}
export type Entry = {
  project: Project
  desk: boolean
  out: boolean
  history: boolean
  branch: string
  batch: string
  items: Commit[]
}
export function summarize(items: Commit[]) {
  const map = new Map<string, FileRow>()
  for (const item of items)
    for (const f of item.files) {
      const key = JSON.stringify([item.branch, f.path])
      const prior = map.get(key)
      if (prior) prior.count++
      else map.set(key, { ...f })
    }
  return [...map.values()]
}
export function stats(f: FileRow) {
  return [1, 0].map(
    (k) => f.lines.filter((l) => Array.isArray(l) && l[k] !== null).length,
  )
}
export const preview = import.meta.env.MODE === 'preview'
