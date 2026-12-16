import { defineCollection } from 'astro:content';
import { glob } from 'astro/loaders';

// The documents live in the repository's docs folder; the site renders them as they are.
const docs = defineCollection({
  loader: glob({ pattern: ['benchmarks.md', 'protocol.md'], base: '../docs' }),
});

export const collections = { docs };
