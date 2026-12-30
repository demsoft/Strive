export type Config = {
   port: number;
   /** Shared with the Strive server: every request in both directions must carry it. */
   sharedSecret: string;
   /** Where the Strive API listens for the reports of the recorder, e.g. http://strive */
   striveApiUrl: string;
   /** The web app the recorder opens, e.g. https://localhost */
   webUrl: string;
   workDir: string;
   storage: {
      endpoint?: string;
      bucket: string;
      accessKeyId: string;
      secretAccessKey: string;
      region: string;
      forcePathStyle: boolean;
   };
   /**
    * Storage of the applications that keep their recordings apart (GOS HRM, another product, a client's own account),
    * by application name. Whatever an application does not set is taken from `storage`.
    */
   applicationStorage: { [application: string]: Config['storage'] };
   video: { width: number; height: number; fps: number; crf: number };
   maxConcurrentRecordings: number;
   /** development: the web app uses a self-signed certificate */
   ignoreHttpsErrors: boolean;
   /** development: chromium host resolver rules, e.g. "MAP *.localhost traefik, MAP localhost traefik" */
   hostResolverRules?: string;
};

export class ConfigError extends Error {}

function int(env: NodeJS.ProcessEnv, name: string, fallback: number, min: number, max: number): number {
   const raw = env[name];
   if (raw === undefined || raw === '') return fallback;

   const value = Number(raw);
   if (!Number.isInteger(value) || value < min || value > max) {
      throw new ConfigError(`${name} must be an integer between ${min} and ${max}, got "${raw}"`);
   }
   return value;
}

export const STORAGE_NAME = /^[a-z0-9][a-z0-9_-]{0,39}$/;

/**
 * STORAGE_APPLICATIONS is one JSON object: {"hrm":{"bucket":"goshrm-recordings"},"rms":{"bucket":"…","accessKeyId":"…",
 * "secretAccessKey":"…","endpoint":"…"}}. An application with only a bucket uses the keys of the default storage (one
 * key for several buckets); one with its own keys is independent of the others.
 */
export function parseApplicationStorage(raw: string | undefined, fallback: Config['storage']): Config['applicationStorage'] {
   if (!raw || !raw.trim()) return {};
   let parsed: unknown;
   try {
      parsed = JSON.parse(raw);
   } catch {
      throw new ConfigError('STORAGE_APPLICATIONS must be a JSON object');
   }
   if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) throw new ConfigError('STORAGE_APPLICATIONS must be a JSON object');

   const result: Config['applicationStorage'] = {};
   for (const [key, value] of Object.entries(parsed as Record<string, unknown>)) {
      const name = key.toLowerCase();
      if (!STORAGE_NAME.test(name)) throw new ConfigError(`STORAGE_APPLICATIONS: "${key}" is not a valid application name`);
      if (!value || typeof value !== 'object') throw new ConfigError(`STORAGE_APPLICATIONS: "${key}" must be an object`);
      const own = value as Record<string, unknown>;
      const text = (field: string) => (typeof own[field] === 'string' && own[field] ? (own[field] as string) : undefined);
      // keys come as a pair: a half-set pair would silently sign with the wrong account
      if (Boolean(text('accessKeyId')) !== Boolean(text('secretAccessKey')))
         throw new ConfigError(`STORAGE_APPLICATIONS: "${key}" needs both accessKeyId and secretAccessKey, or neither`);
      const storage = {
         endpoint: text('endpoint') ?? fallback.endpoint,
         bucket: text('bucket') ?? fallback.bucket,
         accessKeyId: text('accessKeyId') ?? fallback.accessKeyId,
         secretAccessKey: text('secretAccessKey') ?? fallback.secretAccessKey,
         region: text('region') ?? fallback.region,
         forcePathStyle: typeof own.forcePathStyle === 'boolean' ? own.forcePathStyle : fallback.forcePathStyle,
      };
      if (!storage.bucket || !storage.accessKeyId || !storage.secretAccessKey)
         throw new ConfigError(`STORAGE_APPLICATIONS: "${key}" has no bucket or keys, and there is no default storage to take them from`);
      result[name] = storage;
   }
   return result;
}

/** Read the configuration from environment variables, report everything that is missing at once. */
export function loadConfig(env: NodeJS.ProcessEnv = process.env): Config {
   // the default storage may be left out when every application brings its own
   const perApplication = Boolean(env.STORAGE_APPLICATIONS && env.STORAGE_APPLICATIONS.trim());
   const missing = [
      'RECORDER_SHARED_SECRET',
      'STRIVE_API_URL',
      'WEB_URL',
      ...(perApplication ? [] : ['STORAGE_BUCKET', 'STORAGE_ACCESS_KEY_ID', 'STORAGE_SECRET_ACCESS_KEY']),
   ].filter((name) => !env[name]);

   if (missing.length > 0) throw new ConfigError(`Missing environment variables: ${missing.join(', ')}`);

   const sharedSecret = env.RECORDER_SHARED_SECRET as string;
   if (sharedSecret.length < 16) throw new ConfigError('RECORDER_SHARED_SECRET must be at least 16 characters');

   const storage: Config['storage'] = {
         endpoint: env.STORAGE_ENDPOINT || undefined,
         bucket: env.STORAGE_BUCKET ?? '',
         accessKeyId: env.STORAGE_ACCESS_KEY_ID ?? '',
         secretAccessKey: env.STORAGE_SECRET_ACCESS_KEY ?? '',
         region: env.STORAGE_REGION || 'auto',
         forcePathStyle: env.STORAGE_FORCE_PATH_STYLE === 'true',
   };

   return {
      port: int(env, 'PORT', 3000, 1, 65535),
      sharedSecret,
      striveApiUrl: (env.STRIVE_API_URL as string).replace(/\/+$/, ''),
      webUrl: (env.WEB_URL as string).replace(/\/+$/, ''),
      workDir: env.WORK_DIR || '/data/recordings',
      storage,
      applicationStorage: parseApplicationStorage(env.STORAGE_APPLICATIONS, storage),
      video: {
         width: int(env, 'VIDEO_WIDTH', 1280, 320, 3840),
         height: int(env, 'VIDEO_HEIGHT', 720, 240, 2160),
         fps: int(env, 'VIDEO_FPS', 25, 5, 60),
         crf: int(env, 'VIDEO_CRF', 26, 15, 40),
      },
      maxConcurrentRecordings: int(env, 'MAX_CONCURRENT_RECORDINGS', 2, 1, 32),
      ignoreHttpsErrors: env.IGNORE_HTTPS_ERRORS === 'true',
      hostResolverRules: env.HOST_RESOLVER_RULES || undefined,
   };
}
