
interface WowAppClient {
  isEmbedded?: boolean
  emitAppEvent: (channel: string, payload: unknown) => void
}

interface FilePickerType {
  description?: string
  accept: Record<string, string[]>
}

interface Window {
  __WOW_APP_CLIENT__?: WowAppClient
  __WOW_APP_READY__?: boolean
  __exhypervFixturePreset?: string
  webkitAudioContext?: typeof AudioContext
  showOpenFilePicker?: (options: { types?: FilePickerType[], multiple?: boolean, excludeAcceptAllOption?: boolean }) => Promise<FileSystemFileHandle[]>
  showSaveFilePicker?: (options: { suggestedName?: string, types?: FilePickerType[] }) => Promise<FileSystemFileHandle>
}

interface Document {
  _noticeModalEscapeBound?: boolean
}
