<script setup lang="ts">
import { prefs } from './session'
import { ref } from 'vue'
const props = defineProps<{
  field: string
  label: string
  vertical?: boolean
  reverse?: boolean
}>()
const el = ref<HTMLElement>()
let start = 0,
  initial = 0
const moving = ref(false)
function size() {
  const n = props.reverse
    ? el.value!.nextElementSibling
    : el.value!.previousElementSibling
  return n!.getBoundingClientRect()[props.vertical ? 'height' : 'width']
}
function coord(e: PointerEvent) {
  return props.vertical ? e.clientY : e.clientX
}
function change(v: number, d: number) {
  const span =
    el.value!.parentElement!.getBoundingClientRect()[
      props.vertical ? 'height' : 'width'
    ]
  prefs[props.field] = Math.round(
    Math.max(50, Math.min(span - 90, v + (props.reverse ? -d : d))),
  )
}
function down(e: PointerEvent) {
  el.value!.setPointerCapture(e.pointerId)
  start = coord(e)
  initial = size()
  moving.value = true
}
function key(e: KeyboardEvent) {
  const i = (
    props.vertical ? ['ArrowUp', 'ArrowDown'] : ['ArrowLeft', 'ArrowRight']
  ).indexOf(e.key)
  if (i < 0) return
  e.preventDefault()
  change(size(), i ? 16 : -16)
}
</script>
<template>
  <div
    ref="el"
    role="separator"
    tabindex="0"
    :class="[field === 'diff.rail' ? 'grip' : 'splitter', { moving }]"
    :data-axis="vertical ? 'height' : 'width'"
    :aria-label="label"
    :aria-orientation="vertical ? 'horizontal' : 'vertical'"
    :title="label + '，双击复位'"
    @keydown="key"
    @pointerdown="down"
    @pointermove="moving && change(initial, coord($event) - start)"
    @lostpointercapture="moving = false"
    @dblclick="delete prefs[field]"
  ></div>
</template>
