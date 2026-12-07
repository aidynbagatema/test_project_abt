#!/usr/bin/env node
// Создаёт .env из .env.example со случайными ключами.
// Использование: node scripts/new-env.mjs [путь/к/.env] [--force]
import { randomBytes } from 'node:crypto';
import { existsSync, readFileSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const args = process.argv.slice(2);
const force = args.includes('--force');
const target = resolve(args.find((a) => !a.startsWith('--')) ?? join(root, '.env'));

if (existsSync(target) && !force) {
  console.error(`Файл ${target} уже существует. Используйте --force, чтобы перезаписать.\n` +
    'ВНИМАНИЕ: при смене TS_ENCRYPTION_KEY ранее сохранённые вопросы станут нечитаемыми.');
  process.exit(1);
}

const key = () => randomBytes(32).toString('base64');
const out = readFileSync(join(root, '.env.example'), 'utf8')
  .split(/\r?\n/)
  .map((l) => (/^(TS_ENCRYPTION_KEY|TS_SIGNING_KEY|TS_AUDIT_KEY|TS_JWT_KEY)=$/.test(l) ? `${l}${key()}` : l))
  .join('\n');
writeFileSync(target, out, { mode: 0o600 });
console.log(`Создан ${target} с новыми ключами. Файл в .gitignore — не коммитьте его.`);
