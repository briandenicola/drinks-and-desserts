<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { storeToRefs } from 'pinia'
import { useAuthStore } from '../../stores/auth'
import { useRecommendationsStore } from '../../stores/recommendations'
import { usersApi } from '../../services/users'

// Mirrors UserPreferences.MaxTasteEntries / MaxTasteEntryLength on the API
const MAX_ENTRIES = 25
const MAX_LENGTH = 100

type TasteKind = 'likes' | 'dislikes'

const auth = useAuthStore()
const store = useRecommendationsStore()
const { memoryEntries, isLoadingMemory } = storeToRefs(store)

const likes = ref<string[]>([])
const dislikes = ref<string[]>([])
const newLike = ref('')
const newDislike = ref('')
const isSaving = ref(false)
const saveError = ref('')
const showMemory = ref(false)

const lists = { likes, dislikes }
const drafts = { likes: newLike, dislikes: newDislike }

watch(
  () => auth.user?.preferences,
  (prefs) => {
    if (isSaving.value) return
    likes.value = [...(prefs?.tasteLikes ?? [])]
    dislikes.value = [...(prefs?.tasteDislikes ?? [])]
  },
  { immediate: true },
)

const suggested = computed(() => memoryEntries.value.filter((e) => !e.dismissed))
const dismissed = computed(() => memoryEntries.value.filter((e) => e.dismissed))

async function save(nextLikes: string[], nextDislikes: string[]) {
  if (!auth.user) return
  const previous = { likes: likes.value, dislikes: dislikes.value }
  likes.value = nextLikes
  dislikes.value = nextDislikes
  isSaving.value = true
  saveError.value = ''
  try {
    await usersApi.updateMe({
      preferences: { ...auth.user.preferences, tasteLikes: nextLikes, tasteDislikes: nextDislikes },
    })
    await auth.loadUser()
  } catch {
    likes.value = previous.likes
    dislikes.value = previous.dislikes
    saveError.value = 'Could not save your taste preferences. Try again.'
  } finally {
    isSaving.value = false
  }
}

async function add(kind: TasteKind) {
  const value = drafts[kind].value.trim()
  if (!value || isSaving.value) return
  const current = lists[kind].value
  drafts[kind].value = ''
  if (current.length >= MAX_ENTRIES || current.some((v) => v.toLowerCase() === value.toLowerCase())) return

  const next = [...current, value]
  await save(kind === 'likes' ? next : likes.value, kind === 'dislikes' ? next : dislikes.value)
}

async function remove(kind: TasteKind, value: string) {
  if (isSaving.value) return
  const next = lists[kind].value.filter((v) => v !== value)
  await save(kind === 'likes' ? next : likes.value, kind === 'dislikes' ? next : dislikes.value)
}

async function clearMemory() {
  if (!window.confirm('Forget every past suggestion and dismissal? The AI may repeat earlier recommendations.')) return
  await store.clearMemory()
}

function formatDate(iso: string) {
  return new Date(iso).toLocaleDateString()
}

onMounted(() => {
  store.loadMemory()
})
</script>

<template>
  <div class="mb-6 bg-th-card border border-th-edge/50 rounded-xl p-4 space-y-4">
    <div>
      <h2 class="text-th-emphasis text-sm font-medium">Taste Preferences</h2>
      <p class="text-xs text-th-muted mt-1">
        Saved to your profile and applied to every recommendation.
      </p>
    </div>

    <div
      v-for="section in ([
        { kind: 'likes', label: 'Likes', placeholder: 'E.g., peated scotch, dark chocolate', empty: 'Nothing saved yet.' },
        { kind: 'dislikes', label: 'Dislikes', placeholder: 'E.g., coconut, anything too sweet', empty: 'Nothing saved yet.' },
      ] as const)"
      :key="section.kind"
    >
      <label :for="`taste-${section.kind}`" class="block text-sm text-th-accent mb-2">{{ section.label }}</label>
      <div v-if="lists[section.kind].value.length" class="flex flex-wrap gap-2 mb-2">
        <span
          v-for="value in lists[section.kind].value"
          :key="value"
          class="inline-flex items-center gap-1 pl-3 pr-1 py-1 rounded-full text-xs border"
          :class="section.kind === 'likes'
            ? 'bg-th-success/15 border-th-success/40 text-th-success-soft'
            : 'bg-th-danger/15 border-th-danger/40 text-th-danger-soft'"
        >
          {{ value }}
          <button
            type="button"
            :disabled="isSaving"
            :aria-label="`Remove ${value}`"
            class="w-5 h-5 rounded-full hover:bg-th-edge/40 disabled:opacity-50"
            @click="remove(section.kind, value)"
          >×</button>
        </span>
      </div>
      <p v-else class="text-xs text-th-muted mb-2">{{ section.empty }}</p>
      <form class="flex gap-2" @submit.prevent="add(section.kind)">
        <input
          :id="`taste-${section.kind}`"
          v-model="drafts[section.kind].value"
          type="text"
          :maxlength="MAX_LENGTH"
          :placeholder="section.placeholder"
          :disabled="lists[section.kind].value.length >= MAX_ENTRIES"
          class="flex-1 min-w-0 bg-th-inset border border-th-edge/50 rounded-lg px-3 py-2 text-sm text-th-text placeholder-th-muted focus:outline-none focus:border-th-edge disabled:opacity-50"
        />
        <button
          type="submit"
          :disabled="isSaving || !drafts[section.kind].value.trim() || lists[section.kind].value.length >= MAX_ENTRIES"
          class="bg-th-brand hover:bg-th-brand-hover text-th-on-brand text-sm px-3 py-2 rounded-lg transition-colors disabled:opacity-50 disabled:cursor-not-allowed"
        >Add</button>
      </form>
    </div>

    <p v-if="saveError" class="text-xs text-th-danger-soft">{{ saveError }}</p>

    <div class="border-t border-th-edge/40 pt-3">
      <div class="flex items-center justify-between gap-3">
        <div>
          <h3 class="text-th-emphasis text-sm font-medium">Memory</h3>
          <p class="text-xs text-th-muted mt-1">
            <span v-if="isLoadingMemory && !memoryEntries.length">Loading...</span>
            <span v-else-if="!memoryEntries.length">Nothing remembered yet. Past suggestions are tracked so they aren't repeated.</span>
            <span v-else>{{ suggested.length }} past suggestion{{ suggested.length === 1 ? '' : 's' }} remembered, {{ dismissed.length }} dismissed.</span>
          </p>
        </div>
        <button
          v-if="memoryEntries.length"
          type="button"
          class="text-xs text-th-accent hover:text-th-emphasis whitespace-nowrap"
          :aria-expanded="showMemory"
          @click="showMemory = !showMemory"
        >{{ showMemory ? 'Hide' : 'Show' }}</button>
      </div>

      <div v-if="showMemory && memoryEntries.length" class="mt-3 space-y-3">
        <div v-if="dismissed.length">
          <p class="text-xs text-th-muted mb-1">Dismissed — never recommended again</p>
          <ul class="space-y-1">
            <li v-for="entry in dismissed" :key="entry.id" class="flex items-center justify-between gap-2 text-sm text-th-text/80">
              <span class="min-w-0 truncate">{{ entry.name }}</span>
              <button type="button" class="text-xs text-th-accent hover:text-th-emphasis whitespace-nowrap" @click="store.forgetMemoryEntry(entry.id)">Undo</button>
            </li>
          </ul>
        </div>
        <div v-if="suggested.length">
          <p class="text-xs text-th-muted mb-1">Already suggested — avoided unless on a menu</p>
          <ul class="space-y-1 max-h-48 overflow-y-auto">
            <li v-for="entry in suggested" :key="entry.id" class="flex items-center justify-between gap-2 text-sm text-th-text/80">
              <span class="min-w-0 truncate">
                {{ entry.name }}
                <span class="text-xs text-th-muted">· {{ formatDate(entry.lastRecommendedAt) }}<template v-if="entry.timesRecommended > 1"> · {{ entry.timesRecommended }}×</template></span>
              </span>
              <button type="button" class="text-xs text-th-accent hover:text-th-emphasis whitespace-nowrap" @click="store.forgetMemoryEntry(entry.id)">Forget</button>
            </li>
          </ul>
        </div>
        <button type="button" class="text-xs text-th-danger-soft hover:underline" @click="clearMemory">Clear memory</button>
      </div>
    </div>
  </div>
</template>
