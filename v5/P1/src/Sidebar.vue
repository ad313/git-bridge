<script setup lang="ts">
import type { Project } from './model'
import { prefs, px } from './session'
import Icon from './Icon.vue'
import Split from './Split.vue'
defineProps<{
  projects: Project[]
  project?: Project
  branch: string
  desk: boolean
}>()
defineEmits(['select', 'info'])
</script>
<template>
  <aside id="side">
    <div class="bar">
      <button
        class="groupToggle"
        :aria-expanded="!prefs['work.projects']"
        @click="prefs['work.projects'] = !prefs['work.projects']"
      >
        ⌄ 项目 · {{ projects.length }}</button
      ><button
        class="push"
        @click="$emit('info', desk ? '添加本地裸库' : '导入项目授权')"
      >
        <Icon name="plus" />添加
      </button>
    </div>
    <div
      v-show="!prefs['work.projects']"
      class="projects"
      :style="{ height: px('work.groups') }"
    >
      <button
        v-for="v in projects"
        :key="v.name"
        :class="{ active: v === project }"
        @click="$emit('select', v, v.current)"
      >
        <Icon name="repo" />{{ v.name }}
      </button>
    </div>
    <Split
      v-show="!prefs['work.projects']"
      field="work.groups"
      label="调整项目和分支高度"
      vertical
    />
    <div class="bar">
      <button
        class="groupToggle"
        :aria-expanded="!prefs['work.branches']"
        @click="prefs['work.branches'] = !prefs['work.branches']"
      >
        ⌄ {{ desk ? '裸库' : '本地' }}分支
      </button>
    </div>
    <div v-show="!prefs['work.branches']">
      <button
        v-for="v in project?.branches"
        :key="v"
        :class="{ active: v === branch }"
        @click="$emit('select', project, v)"
      >
        <Icon name="branch" />{{ v
        }}<em class="push" v-if="!desk && v === project?.current">当前</em>
      </button>
    </div>
    <hr />
    <button :disabled="!project" @click="$emit('info', '项目设置')">
      <Icon name="link" />项目设置
    </button>
  </aside>
</template>
