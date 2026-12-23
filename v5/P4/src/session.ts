import { ref, reactive, watch } from 'vue'
export const notice = ref('')
const key = 'GitBridge.P2.layout.v1'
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

