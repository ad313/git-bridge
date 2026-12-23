<script setup lang="ts">
const icons = {
  repo: 'M5 3h14v18H5Q3 21 3 19V5Q3 3 5 3M3 18q0-2 2-2h14M8 7h6',
  branch:
    'M6 3v12m3 3a3 3 0 1 1-6 0 3 3 0 1 1 6 0M21 6a3 3 0 1 1-6 0 3 3 0 1 1 6 0M18 9q0 9-9 9',
  box: 'M3 8l9-5 9 5v10l-9 4-9-4zM3 8l9 5 9-5m-9 5v9',
  time: 'M3 11a9 9 0 1 1 2 7M3 5v6h5m4-4v6l4 2',
  down: 'M12 3v12m-5-5 5 5 5-5M4 15v5h16v-5',
  up: 'M12 15V3m-5 5 5-5 5 5M4 15v5h16v-5',
  plus: 'M4 12h16M12 4v16',
  pc: 'M3 4h18v13H3zM8 21h8m-4 0v-4',
  link: 'M9 15l6-6M8 10l-3 3a4 4 0 0 0 6 6l3-3M10 8l3-3a4 4 0 0 1 6 6l-3 3',
}
defineProps<{ name: string; size?: number }>()
</script>
<template>
  <svg
    :width="size || 17"
    :height="size || 17"
    viewBox="0 0 24 24"
    fill="none"
    stroke="currentColor"
    stroke-width="1.8"
    stroke-linecap="round"
    stroke-linejoin="round"
    aria-hidden="true"
  >
    <path :d="icons[name as keyof typeof icons]" />
  </svg>
</template>
