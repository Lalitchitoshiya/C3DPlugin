#!/usr/bin/env node
/*
 * Session handoff hook. Node built-ins only, so it runs the same on every OS.
 *
 *   node save-handoff.js          SessionEnd: write .claude/handoff.md from the transcript
 *   node save-handoff.js --load   SessionStart: print .claude/handoff.md into the context
 *
 * Always exits 0: a handoff problem must never get in the way of a session.
 */
'use strict';

const fs = require('fs');
const path = require('path');

// Located from this script, not from cwd, which may be a subfolder of the project.
const PROJECT_DIR = path.resolve(__dirname, '..', '..');
const HANDOFF = path.join(PROJECT_DIR, '.claude', 'handoff.md');

const FRESH_MS = 60 * 1000;
const MAX_PROMPTS = 5;
// Word budgets; together with the headings they keep the file under 300 words.
const PROMPT_WORDS = 25;
const FILES_WORDS = 50;
const STATUS_WORDS = 85;

const countWords = (s) => s.split(/\s+/).filter(Boolean).length;

function truncate(text, max) {
  const words = text.split(/\s+/).filter(Boolean);
  const short = words.slice(0, max).join(' ');
  // The character cap covers text without spaces, such as long URLs.
  const capped = short.slice(0, max * 12);
  return words.length > max || capped.length < short.length ? capped + '…' : capped;
}

function load() {
  if (!fs.existsSync(HANDOFF)) return;
  const text = fs.readFileSync(HANDOFF, 'utf8').trim();
  if (text) process.stdout.write(`[Previous Session Context Loaded]\n\n${text}\n`);
}

function textOf(content) {
  if (typeof content === 'string') return content;
  if (!Array.isArray(content)) return '';
  return content
    .filter((b) => b && b.type === 'text' && typeof b.text === 'string')
    .map((b) => b.text)
    .join('\n');
}

/** What the user typed, without the markup Claude Code adds. '' if nothing is left. */
function cleanPrompt(raw) {
  const command = /<command-name>\s*(.*?)\s*<\/command-name>/s.exec(raw);
  if (command) {
    const args = /<command-args>(.*?)<\/command-args>/s.exec(raw);
    return `${command[1]} ${args ? args[1] : ''}`.trim();
  }
  const text = raw
    .replace(/<(system-reminder|ide_[a-z_]+|local-command-[a-z]+|task-notification)\b[^>]*>.*?<\/\1>/gs, '')
    .replace(/<\/?pasted_content\b[^>]*>/g, '')
    .trim();
  return text.startsWith('[Request interrupted by user') ? '' : text;
}

/** Project-relative with forward slashes; absolute if outside the project. */
function displayPath(file) {
  const rel = path.relative(PROJECT_DIR, path.resolve(PROJECT_DIR, file));
  const outside = rel === '..' || rel.startsWith('..' + path.sep) || path.isAbsolute(rel);
  return (outside ? file : rel).replace(/\\/g, '/');
}

function parseTranscript(file) {
  const prompts = [];
  const edits = new Map(); // tool_use id -> path, in call order
  let status = '';

  for (const line of fs.readFileSync(file, 'utf8').split('\n')) {
    let entry;
    try {
      entry = JSON.parse(line);
    } catch {
      continue; // blank or half-written line
    }
    if (!entry || !entry.message || entry.isSidechain) continue;
    const content = entry.message.content;
    const blocks = Array.isArray(content) ? content : [];

    if (entry.type === 'user') {
      // A failed or declined edit changed nothing.
      for (const b of blocks) {
        if (b && b.type === 'tool_result' && b.is_error) edits.delete(b.tool_use_id);
      }
      const injected =
        entry.isMeta || entry.isCompactSummary || (entry.origin && entry.origin.kind !== 'human');
      const prompt = injected ? '' : cleanPrompt(textOf(content));
      if (prompt) prompts.push(prompt);
    } else if (entry.type === 'assistant' && !entry.isApiErrorMessage) {
      const text = textOf(content).trim();
      if (text) status = text;
      for (const b of blocks) {
        if (!b || b.type !== 'tool_use' || (b.name !== 'Edit' && b.name !== 'Write')) continue;
        if (b.input && b.input.file_path) edits.set(b.id, displayPath(b.input.file_path));
      }
    }
  }

  const files = [...new Set(edits.values())].filter((f) => f !== '.claude/handoff.md');
  return { prompts: prompts.slice(-MAX_PROMPTS), files, status };
}

function fileLines(files) {
  if (!files.length) return ['- None'];
  const lines = [];
  let words = 0;
  // Newest first, so the budget drops the oldest edits.
  for (const f of [...files].reverse()) {
    words += countWords(f) + 1;
    if (words > FILES_WORDS) break;
    lines.push(`- ${f}`);
  }
  if (lines.length < files.length) lines.push(`- …and ${files.length - lines.length} more`);
  return lines;
}

function save() {
  const payload = JSON.parse(fs.readFileSync(0, 'utf8').replace(/^\uFEFF/, ''));

  // A handoff this recent is probably a manual /handoff, which is better than ours.
  if (fs.existsSync(HANDOFF) && Date.now() - fs.statSync(HANDOFF).mtimeMs < FRESH_MS) return;

  const transcript = payload.transcript_path;
  if (!transcript) return;
  const { prompts, files, status } = parseTranscript(
    path.resolve(payload.cwd || PROJECT_DIR, transcript)
  );
  // Opened and closed without a prompt: keep the previous handoff.
  if (!prompts.length) return;

  const markdown = [
    '# Session Handoff (auto-saved)',
    '',
    `Saved: ${new Date().toISOString()}`,
    '',
    '## Recent Prompts',
    '',
    ...prompts.map((p, i) => `${i + 1}. ${truncate(p, PROMPT_WORDS)}`),
    '',
    '## Modified Files',
    '',
    ...fileLines(files),
    '',
    '## Last Status',
    '',
    truncate(status, STATUS_WORDS) || 'No assistant response recorded.',
    '',
  ].join('\n');

  // Write then rename, so a killed process cannot leave a half-written handoff.
  const tmp = `${HANDOFF}.${process.pid}.tmp`;
  fs.writeFileSync(tmp, markdown, 'utf8');
  fs.renameSync(tmp, HANDOFF);
}

try {
  if (process.argv.includes('--load')) load();
  else save();
} catch (err) {
  process.stderr.write(`save-handoff: ${err.message}\n`);
}
