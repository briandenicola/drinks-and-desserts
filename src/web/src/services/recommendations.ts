import api from './api'

export interface RecommendationRequest {
  preferences?: string
  menuPhoto?: string
  itemTypes?: string[]
  limit?: number
}

export interface RecommendedItem {
  name: string
  type: string
  brand?: string
  category?: string
  confidence: number
  reason: string
  similarToItemId?: string
  matchedFromMenu: boolean
  previouslyRecommended?: boolean
}

export interface RecommendationResponse {
  recommendations: RecommendedItem[]
  reasoning?: string
  basedOnItems: string[]
  extractedMenuItems?: string[]
}

export interface RecommendationThread {
  id: string
  userId: string
  request: RecommendationRequest
  recommendations: RecommendedItem[]
  reasoning?: string
  basedOnItems: string[]
  extractedMenuItems?: string[]
  createdAt: string
}

export interface RecommendationMemoryEntry {
  id: string
  name: string
  type?: string
  brand?: string
  firstRecommendedAt: string
  lastRecommendedAt: string
  timesRecommended: number
  dismissed: boolean
  dismissedAt?: string
}

export interface RecommendationMemory {
  id: string
  userId: string
  entries: RecommendationMemoryEntry[]
  updatedAt: string
}

export interface UserRatingProfile {
  userId: string
  topRatedItems: Array<{
    itemId: string
    name: string
    type: string
    brand?: string
    category?: string
    rating: number
    details?: string
    aiSummary?: string
  }>
  itemTypePreferences: Record<
    string,
    {
      count: number
      averageRating: number
      topRated: string[]
    }
  >
  averageRating: number
  totalRatedItems: number
}

export const recommendationsApi = {
  getRecommendations: (request: RecommendationRequest) =>
    api.post<RecommendationResponse>('/recommendations', request),

  getUserProfile: () => api.get<UserRatingProfile>('/recommendations/profile'),

  extractMenuItems: (photoUrl: string) =>
    api.post<string[]>('/recommendations/extract-menu', { photoUrl }),

  saveThread: (request: RecommendationRequest, response: RecommendationResponse) =>
    api.post<RecommendationThread>('/recommendations/threads', { request, response }),

  getThreads: () => api.get<RecommendationThread[]>('/recommendations/threads'),

  getThread: (id: string) => api.get<RecommendationThread>(`/recommendations/threads/${id}`),

  deleteThread: (id: string) => api.delete(`/recommendations/threads/${id}`),

  getMemory: () => api.get<RecommendationMemory>('/recommendations/memory'),

  dismiss: (item: { name: string; type?: string; brand?: string }) =>
    api.post<RecommendationMemory>('/recommendations/memory/dismiss', item),

  removeMemoryEntry: (entryId: string) =>
    api.delete(`/recommendations/memory/${encodeURIComponent(entryId)}`),

  clearMemory: () => api.delete('/recommendations/memory'),
}
