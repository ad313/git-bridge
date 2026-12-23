import { ref, reactive, watch } from 'vue'
type Bridge = {
  Run: (id: string, op: string) => Promise<void>
  Cancel: (id: string) => Promise<void>
}
const host = () => (window as any).go?.main?.Bridge as Bridge | undefined
export const notice = ref(''),
  progress = ref('')
let active = ''
export function cancel() {
  const id = active
  active = ''
  progress.value = ''
  if (id)
    host()
      ?.Cancel(id)
      .catch(() => (notice.value = '取消请求失败，请重新检查状态'))
}
export async function run(op: 'view' | 'confirm', apply: () => void) {
  if (active && op === 'confirm') return
  cancel()
  const id = (active = crypto.randomUUID())
  progress.value = op === 'view' ? '正在加载…' : '正在确认…'
  notice.value = ''
  try {
    if (host()) await host()!.Run(id, op)
    else await new Promise((r) => setTimeout(r, 240))
    if (active === id) apply()
  } catch (e) {
    if (active === id) notice.value = '请求失败，未写入。请重试。' + String(e)
  } finally {
    if (active === id) {
      active = ''
      progress.value = ''
    }
  }
}
const key = 'GitBridge.P1.layout.v1'
export const prefs = reactive<Record<string, number | boolean>>({})
try {
  const data = JSON.parse(localStorage.getItem(key) || '{}')
  for (const [k, v] of Object.entries(data)) {
    if (
      !/^(work|diff|import|export|inHistory|outHistory)\.(sidebar|lower|summary|groups|rail|ratio|fold|max|projects|branches)$/.test(
        k,
      )
    )
      continue
    if (
      /\.(fold|max|projects|branches)$/.test(k)
        ? typeof v === 'boolean'
        : typeof v === 'number' && v >= 40 && v <= 4000
    )
      prefs[k] = v as boolean | number
  }
} catch {
  notice.value = '布局记录损坏，已恢复默认布局'
}
watch(prefs, () => {
  try {
    localStorage.setItem(key, JSON.stringify(prefs))
  } catch {
    notice.value = '无法保存布局，本次调整仅当前有效'
  }
})
export function reset(scope: string) {
  for (const k of Object.keys(prefs))
    if (k.startsWith(scope + '.')) delete prefs[k]
}
export function px(key: string) {
  return prefs[key] ? prefs[key] + 'px' : undefined
}
