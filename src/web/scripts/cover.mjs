// Compresses the owner's cover photograph for the app. Run again if the photograph changes.
import sharp from 'sharp'

const source = new URL('../../../docs/design/sign-in-cover.png', import.meta.url)
const { fileURLToPath } = await import('node:url')
await sharp(fileURLToPath(source)).webp({ quality: 72 }).toFile(fileURLToPath(new URL('../src/auth/cover.webp', import.meta.url)))
