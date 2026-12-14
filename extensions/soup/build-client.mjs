import { bundle } from '../../build-client.mjs'

export const bundleClient = destination => bundle(new URL('./client/index.js', import.meta.url), destination)
