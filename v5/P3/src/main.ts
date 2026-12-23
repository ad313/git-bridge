import { createApp } from 'vue'
import App from './App.vue'
import './prototype.css'
import './layout.css'
import './p2.css'

window.open = () => null
for (const event of ['click', 'auxclick', 'dragover', 'drop', 'submit']) {
  document.addEventListener(event, (e) => {
    if (event !== 'click' && event !== 'auxclick' || (e.target as Element)?.closest?.('a,area')) e.preventDefault()
  }, true)
}
const navigation = (window as Window & { navigation?: EventTarget }).navigation
navigation?.addEventListener('navigate', (event) => { if (event.cancelable) event.preventDefault() })
createApp(App).mount('#app')

