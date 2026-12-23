import { createApp } from 'vue'
import App from './App.vue'
import './prototype.css'
import './layout.css'
window.open = () => null
for (const event of ['click', 'auxclick', 'dragover', 'drop', 'submit'])
  document.addEventListener(
    event,
    (e) => {
      if (
        !event.includes('click') ||
        (e.target as Element)?.closest?.('a,area')
      )
        e.preventDefault()
    },
    true,
  )
if ('navigation' in window)
  (window as any).navigation.addEventListener('navigate', (e: Event) => {
    if (e.cancelable) e.preventDefault()
  })
async function start() {
  const projects =
    import.meta.env.MODE === 'preview' ? (await import('./demo')).projects : []
  createApp(App, { projects }).mount('#app')
  // Signal native readiness after mounting all four navigation entries and checking the binding.
  const native = (window as any).runtime
  if (native && document.querySelectorAll('nav button').length === 4) {
    try {
      await (window as any).go.main.Bridge.Run(crypto.randomUUID(), 'view')
      native.WindowSetTitle(
        'GitBridge V5 · P1 · ' + (projects.length ? '交互预览' : '工作区'),
      )
    } catch {
      document.querySelector('[role=status]')!.textContent =
        '桌面服务初始化失败，请重新启动'
    }
  }
}
start()
