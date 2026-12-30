import { createReadStream, statSync } from 'node:fs';
import { S3Client } from '@aws-sdk/client-s3';
import { Upload } from '@aws-sdk/lib-storage';
import { Config } from './config';
import { Logger } from './logger';
import { Uploader } from './types';

/** Uploads to an S3 compatible store (Cloudflare R2, MinIO, AWS S3) as a multipart upload. */
export class S3Uploader implements Uploader {
   private readonly clients = new Map<string, { client: S3Client; bucket: string }>();

   constructor(
      private readonly config: Config['storage'],
      private readonly log: Logger,
      private readonly applications: Config['applicationStorage'] = {},
   ) {}

   has(storage: string): boolean {
      return Object.prototype.hasOwnProperty.call(this.applications, storage);
   }

   /** One client per storage, made when first used. An unknown name is refused: never the wrong company's bucket. */
   private target(storage?: string | null) {
      const name = storage ?? '';
      let target = this.clients.get(name);
      if (!target) {
         if (name && !this.has(name)) throw new Error(`No storage is set up for "${name}"`);
         const config = name ? this.applications[name] : this.config;
         target = {
            bucket: config.bucket,
            client: new S3Client({
               region: config.region,
               endpoint: config.endpoint,
               forcePathStyle: config.forcePathStyle,
               credentials: { accessKeyId: config.accessKeyId, secretAccessKey: config.secretAccessKey },
            }),
         };
         this.clients.set(name, target);
      }
      return target;
   }

   async upload(file: string, storageKey: string, storage?: string | null): Promise<number> {
      const { client, bucket } = this.target(storage);
      const size = statSync(file).size;

      const upload = new Upload({
         client,
         params: {
            Bucket: bucket,
            Key: storageKey,
            Body: createReadStream(file),
            ContentType: storageKey.endsWith('.zip') ? 'application/zip' : storageKey.endsWith('.m4a') ? 'audio/mp4' : 'video/mp4',
         },
         // parts of equal size are required by R2, the last one may be smaller
         partSize: 16 * 1024 * 1024,
         queueSize: 3,
         leavePartsOnError: false,
      });

      let lastLogged = 0;
      upload.on('httpUploadProgress', (progress) => {
         const percent = progress.loaded && size ? Math.floor((progress.loaded / size) * 100) : 0;
         if (percent >= lastLogged + 20) {
            lastLogged = percent;
            this.log.info('Upload progress', { storageKey, percent });
         }
      });

      await upload.done();
      return size;
   }
}
