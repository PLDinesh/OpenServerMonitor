export type UserRole = 'ReadOnly' | 'PowerUser' | 'Admin';

export interface AuthUser {
  id: string;
  email: string;
  displayName: string;
  role: UserRole;
}

export interface ServerSummary {
  id: string;
  hostname: string;
  displayName: string;
  osType: string;
  osVersion?: string;
  architecture?: string;
  status: 'Pending' | 'Online' | 'Warning' | 'Critical' | 'Offline' | string;
  lastSeenUtc?: string;
  groupId?: string | null;
  isAws: boolean;
  awsRegion?: string;
  awsInstanceType?: string;
}

export interface ServerGroupNode {
  id: string;
  name: string;
  description?: string;
  tag?: string;
  servers: ServerSummary[];
}

export interface GroupsResponse {
  groups: ServerGroupNode[];
  ungrouped: ServerSummary[];
}

export interface ServerDetail extends ServerSummary {
  agentVersion?: string;
  groupName?: string;
  collectionIntervalSeconds: number;
  configVersion: number;
  excludedDisks: string[];
  logCollectionEnabled: boolean;
  minLogLevel: 'Critical' | 'Error' | 'Warning' | 'Information' | string;
  logChannels: string[];
  cpuAlertThreshold: number;
  memoryAlertThreshold: number;
  diskAlertThreshold: number;
  hasGoogleChatWebhook: boolean;
  hasTeamsWebhook: boolean;
  emailAlertsEnabled: boolean;
  emailRecipients?: string;
  publicKey: string;
  hasPendingKey: boolean;
  keyRotatedAtUtc?: string;
  isActive: boolean;
  createdAtUtc: string;
}

export interface CpuMetric {
  recordedAtUtc: string;
  totalPercent: number;
  userPercent: number;
  systemPercent: number;
  ioWaitPercent: number;
  idlePercent: number;
  perCorePercentJson: string;
  loadAverage1m?: number;
  loadAverage5m?: number;
  loadAverage15m?: number;
  coreCount: number;
}

export interface MemoryMetric {
  recordedAtUtc: string;
  totalBytes: number;
  usedBytes: number;
  availableBytes: number;
  cachedBytes: number;
  buffersBytes: number;
  usedPercent: number;
  swapTotalBytes: number;
  swapUsedBytes: number;
  swapUsedPercent: number;
}

export interface DiskMetric {
  recordedAtUtc: string;
  mountPoint: string;
  filesystem: string;
  totalBytes: number;
  usedBytes: number;
  freeBytes: number;
  usedPercent: number;
  readIops: number;
  writeIops: number;
  readBytesPerSec: number;
  writeBytesPerSec: number;
}

export interface PhysicalDiskHealth {
  deviceId: string;
  model: string;
  serialNumber: string;
  firmwareVersion: string;
  sizeBytes: number;
  busType: string;
  mediaType: string;
  mediumLabel: string;
  mountPoints: string[];
  smartSupported: boolean;
  healthStatus: 'Healthy' | 'Warning' | 'Critical' | 'Unavailable' | string;
  lifeRemainingPercent?: number | null;
  temperatureC?: number | null;
  totalBytesWritten?: number | null;
  totalBytesRead?: number | null;
  powerOnHours?: number | null;
  powerCycleCount?: number | null;
  reallocatedSectors?: number | null;
  pendingSectors?: number | null;
  mediaErrors?: number | null;
  availableSparePercent?: number | null;
  dataSource: string;
  collectedAtUtc: string;
}

export interface DiskHealthResponse {
  available: boolean;
  collectedAtUtc?: string | null;
  disks: PhysicalDiskHealth[];
}

export interface StorageNode {
  name: string;
  path: string;
  sizeBytes: number;
  fileCount: number;
  directoryCount: number;
  isDirectory: boolean;
  extension?: string | null;
  children: StorageNode[];
}

export interface ExtensionStat {
  extension: string;
  totalBytes: number;
  fileCount: number;
  percentOfScanned: number;
}

export interface LargestFile {
  name: string;
  fullPath: string;
  sizeBytes: number;
  extension: string;
  lastModifiedUtc: string;
}

export interface DiskAnalysisSummary {
  scanId: string;
  mountPoint: string;
  status: 'Pending' | 'Running' | 'Completed' | 'Failed' | string;
  errorMessage?: string | null;
  totalScannedBytes: number;
  totalFiles: number;
  totalDirectories: number;
  skippedDirectories: number;
  isPartial: boolean;
  durationMs: number;
  requestedAtUtc: string;
  completedAtUtc?: string | null;
}

export interface DiskAnalysisDetail extends DiskAnalysisSummary {
  rootNode?: StorageNode | null;
  topExtensions: ExtensionStat[];
  largestFiles: LargestFile[];
}

export interface DiskAnalysisResponse {
  scans: DiskAnalysisSummary[];
  detail?: DiskAnalysisDetail | null;
}

export interface ServiceLogLine {
  timestampUtc: string;
  level: 'Critical' | 'Error' | 'Warning' | 'Information' | string;
  eventId: number;
  message: string;
}

export interface ServiceItem {
  name: string;
  displayName: string;
  description: string;
  status: string;
  subState: string;
  startupType: string;
  account: string;
  pid?: number | null;
  memoryBytes?: number | null;
  exitCode?: number | null;
  isFailed: boolean;
  failureReason: string;
  startedAtUtc?: string | null;
  recentLogs: ServiceLogLine[];
}

export interface ScheduledTaskRun {
  timestampUtc: string;
  eventId: number;
  outcome: string;
  resultCode: string;
  message: string;
}

export interface ScheduledTaskItem {
  name: string;
  path: string;
  state: string;
  description: string;
  author: string;
  lastRunTimeUtc?: string | null;
  nextRunTimeUtc?: string | null;
  lastTaskResult?: number | null;
  lastTaskResultText: string;
  numberOfMissedRuns: number;
  actionsSummary: string;
  runHistory: ScheduledTaskRun[];
}

export interface ServicesResponse {
  available: boolean;
  osType: string;
  collectedAtUtc?: string | null;
  taskHistoryEnabled: boolean;
  services: ServiceItem[];
  scheduledTasks: ScheduledTaskItem[];
}

export interface ServiceLogFetchResponse {
  available: boolean;
  requestId?: string;
  serviceName?: string;
  status: 'None' | 'Pending' | 'Running' | 'Completed' | 'Failed' | string;
  errorMessage?: string | null;
  requestedAtUtc?: string;
  completedAtUtc?: string | null;
  lines: ServiceLogLine[];
}

export interface ProcessMetric {
  recordedAtUtc: string;
  pid: number;
  name: string;
  username: string;
  state: string;
  cpuPercent: number;
  workingSetBytes: number;
  privateBytes: number;
  commandLine: string;
  threadCount: number;
}

export interface SessionMetric {
  recordedAtUtc: string;
  sessionId: string;
  username: string;
  sessionType: string;
  clientHost: string;
  state: string;
  logonTimeUtc?: string;
}

export interface NetworkMetric {
  recordedAtUtc: string;
  interfaceName: string;
  macAddress: string;
  ipv4Addresses: string;
  ipv6Addresses: string;
  linkSpeedMbps: number;
  status: string;
  rxBytesPerSec: number;
  txBytesPerSec: number;
  rxPacketsPerSec: number;
  txPacketsPerSec: number;
  rxErrors: number;
  txErrors: number;
  rxDrops: number;
  txDrops: number;
}

export interface AlertPayload {
  alertEventId: string;
  agentId: string;
  hostname: string;
  displayName: string;
  ruleKey: string;
  severity: number;
  title: string;
  message: string;
  occurredAtUtc: string;
}

export interface ManagedUser {
  id: string;
  email: string;
  displayName: string;
  role: UserRole;
  isActive: boolean;
  lastLoginAtUtc?: string | null;
  createdAtUtc: string;
}

export interface PendingInvite {
  id: string;
  email: string;
  role: UserRole;
  expiresAtUtc: string;
  createdAtUtc: string;
}

export interface AuditLogEntry {
  id: string;
  userEmail: string;
  action: string;
  targetType: string;
  targetId?: string | null;
  details?: string | null;
  occurredAtUtc: string;
}

export interface InstallerFile {
  name: string;
  sizeBytes: number;
  sha256: string;
  downloadUrl: string;
  updatedAtUtc: string;
}

export interface SystemLogEntry {
  id: number;
  recordedAtUtc: string;
  channel: string;
  source: string;
  eventId: number;
  level: 'Critical' | 'Error' | 'Warning' | 'Information' | string;
  levelCode: number;
  message: string;
}

export interface InstalledPackage {
  name: string;
  version: string;
  publisherOrArch: string;
  installDate: string;
}

export interface DeployedUpdate {
  hotFixId: string;
  description: string;
  installedOn: string;
  installedBy: string;
}

export interface PendingUpdate {
  name: string;
  currentVersion: string;
  availableVersion: string;
  categoryOrRepo: string;
  isSecurity: boolean;
}

export interface SystemInfoResponse {
  available: boolean;
  cpuModel?: string;
  physicalCores?: number;
  logicalCores?: number;
  osName?: string;
  osVersion?: string;
  kernelVersion?: string;
  architecture?: string;
  uptimeSeconds?: number;
  packageManager?: string;
  collectedAtUtc?: string;
  installedPackages?: InstalledPackage[];
  deployedUpdates?: DeployedUpdate[];
  pendingUpdates?: PendingUpdate[];
}

export function formatBytes(bytes: number): string {
  if (!bytes || bytes <= 0) return '0 B';
  const units = ['B', 'KB', 'MB', 'GB', 'TB'];
  let idx = 0;
  let val = bytes;
  while (val >= 1024 && idx < units.length - 1) {
    val /= 1024;
    idx++;
  }
  return `${val.toFixed(idx === 0 ? 0 : 1)} ${units[idx]}`;
}
