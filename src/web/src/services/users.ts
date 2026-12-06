import api from './api'

export type UserRole = 'user' | 'admin'

export interface User {
  id: string
  displayName: string
  email: string
  role: UserRole
  authProvider: string
  preferences: {
    favoriteTypes: string[]
    defaultView: string
    collectionSort: string
    collectionSortDirection?: 'asc' | 'desc'
    collectionFilter?: string
    venueSort: string
    venueSortDirection?: 'asc' | 'desc'
    venueFilter?: string
    pushoverAppToken?: string
    pushoverUserKey?: string
    pushoverEnabled?: boolean
    pushoverSound?: boolean
    theme?: string | null
    /** Standing likes/dislikes the recommendation engine applies to every request */
    tasteLikes?: string[] | null
    tasteDislikes?: string[] | null
  }
  createdAt: string
  updatedAt: string
}

export interface Prompt {
  id: string
  name: string
  description: string
  content: string
  updatedAt: string
  updatedBy: string | null
}

export interface LoggingSettings {
  defaultLevel: string
  categoryLevels: Record<string, string>
}

export interface LoggingSettingsResponse {
  settings: LoggingSettings
  availableCategories: Record<string, string>
  availableLevels: string[]
}

export interface AdminAuthSettings {
  oidcPublicOrigin?: string | null
}

export interface AdminAuthSettingsResponse {
  settings: AdminAuthSettings
  effectiveOidcPublicOrigin?: string | null
  fallbackOidcPublicOrigin?: string | null
}

export interface AdminAuthSettingsUpdate {
  oidcPublicOrigin: string
}

export interface FoundryStatus {
  endpoint: string
  projectEndpoint: string
  visionModel: string
  reasoningModel: string
  isEndpointConfigured: boolean
  isProjectConfigured: boolean
  agentValidation: {
    status: string
    foundAgents: string[]
    missingAgents: string[]
    error: string | null
  }
  connectivityTest: {
    status: string
    message: string
    latencyMs: number | null
    testedAt: string
  } | null
  modelSource: AiModelSource
  lastAgentSync: AgentSyncResult | null
  checkedAt: string
}

export type AiModelSource = 'admin' | 'environment' | 'none'

export interface AgentSyncResult {
  status: 'ok' | 'partial' | 'error' | 'skipped' | string
  message: string
  visionModel: string
  reasoningModel: string
  synced: string[]
  failed: string[]
  syncedAt: string
}

export interface AdminAiSettings {
  visionModel: string | null
  reasoningModel: string | null
}

export interface AdminAiSettingsUpdate {
  visionModel: string
  reasoningModel: string
  syncAgents?: boolean
}

export interface AdminAiSettingsResponse {
  settings: AdminAiSettings
  effectiveVisionModel: string | null
  effectiveReasoningModel: string | null
  fallbackVisionModel: string | null
  fallbackReasoningModel: string | null
  source: AiModelSource
  isConfigured: boolean
  updatedAt: string | null
  updatedBy: string | null
  agentSync: AgentSyncResult | null
}

export interface ApiKeyResponse {
  id: string
  name: string
  prefix: string
  createdAt: string
  lastUsedAt: string | null
  isRevoked: boolean
  capabilities: string[]
}

export interface CreateApiKeyResponse {
  id: string
  name: string
  key: string
  prefix: string
  createdAt: string
  capabilities: string[]
}

export interface McpSettings {
  enabled: boolean
}

export interface DashboardStats {
  summary: {
    totalItems: number
    drinkCount: number
    dessertCount: number
    oysterCount: number
    avgDrinkRating: number
    avgDessertRating: number
    avgOysterRating: number
    wishlistSize: number
    totalVenues: number
  }
  thisMonth: {
    newItemsCaptured: number
    venuesVisited: number
    wishlistConversions: number
    month: string
  }
  recentActivity: {
    captureId: string
    status: 'processing' | 'complete' | 'failed'
    thumbnailUrls: string[]
    itemCount: number
    createdAt: string
    venueName: string | null
  }[]
}

export interface RatingBucket {
  rating: number
  category: 'drink' | 'dessert' | 'oyster'
  count: number
}

export interface RatingDistribution {
  buckets: RatingBucket[]
}

export const usersApi = {
  getMe: () => api.get<User>('/users/me'),

  updateMe: (data: { displayName?: string; preferences?: User['preferences'] }) =>
    api.put<User>('/users/me', data),

  // API Keys
  listApiKeys: () => api.get<ApiKeyResponse[]>('/users/me/api-keys'),

  createApiKey: (name: string, capabilities?: string[]) =>
    api.post<CreateApiKeyResponse>('/users/me/api-keys', { name, capabilities }),

  updateApiKey: (keyId: string, capabilities: string[]) =>
    api.patch<ApiKeyResponse>(`/users/me/api-keys/${keyId}`, { capabilities }),

  revokeApiKey: (keyId: string) =>
    api.delete(`/users/me/api-keys/${keyId}`),

  // Admin - Users
  listUsers: () => api.get<User[]>('/admin/users'),

  updateRole: (userId: string, role: UserRole) =>
    api.put<User>(`/admin/users/${userId}/role`, { role }),

  resetPassword: (userId: string, newPassword: string) =>
    api.put(`/admin/users/${userId}/password`, { newPassword }),

  deleteUser: (userId: string) =>
    api.delete(`/admin/users/${userId}`),

  // Admin - Prompts
  listPrompts: () => api.get<Prompt[]>('/admin/prompts'),

  updatePrompt: (id: string, content: string) =>
    api.put<Prompt>(`/admin/prompts/${id}`, { content }),

  // Admin - Settings
  getAdminSettings: () => api.get<AdminAuthSettingsResponse>('/admin/auth-settings'),

  updateAdminSettings: (settings: AdminAuthSettingsUpdate) =>
    api.put<AdminAuthSettingsResponse>('/admin/auth-settings', settings),

  // Admin - Logging
  getLoggingSettings: () => api.get<LoggingSettingsResponse>('/admin/logging'),

  updateLoggingSettings: (settings: LoggingSettings) =>
    api.put<LoggingSettings>('/admin/logging', settings),

  changePassword: (data: { currentPassword: string; newPassword: string }) =>
    api.put('/users/me/password', data),

  exportData: () =>
    api.get('/users/me/export', { responseType: 'blob' }),

  getStats: () =>
    api.get('/users/me/stats'),

  getDashboard: () =>
    api.get<DashboardStats>('/users/me/dashboard'),

  getRatingDistribution: () =>
    api.get<RatingDistribution>('/users/me/stats/ratings-distribution'),

  // Admin - Foundry
  getFoundryStatus: () => api.get<FoundryStatus>('/admin/foundry'),

  testFoundryConnectivity: () => api.post<FoundryStatus>('/admin/foundry/test'),

  syncFoundryAgents: () => api.post<FoundryStatus>('/admin/foundry/sync-agents'),

  // Admin - AI model deployments (editable in-app; overrides the environment seed)
  getAiSettings: () => api.get<AdminAiSettingsResponse>('/admin/ai-settings'),

  updateAiSettings: (settings: AdminAiSettingsUpdate) =>
    api.put<AdminAiSettingsResponse>('/admin/ai-settings', settings),

  // Admin - MCP server
  getMcpSettings: () => api.get<McpSettings>('/admin/mcp-settings'),

  updateMcpSettings: (settings: McpSettings) =>
    api.put<McpSettings>('/admin/mcp-settings', settings),
}
