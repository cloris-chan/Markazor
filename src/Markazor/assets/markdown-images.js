import { fromMarkdown } from 'mdast-util-from-markdown';
import { toMarkdown } from 'mdast-util-to-markdown';
import { gfmFromMarkdown, gfmToMarkdown } from 'mdast-util-gfm';
import { gfm } from 'micromark-extension-gfm';

function visit(node, action) {
  action(node);
  node.children?.forEach(child => visit(child, action));
}

// Discover and rewrite destinations through the same syntax tree. Code, prose
// and ordinary links are never upload or publication instructions.
export function getImageUrls(markdown) {
  const urls = new Set();
  if (markdown) transformImages(markdown, url => { urls.add(url); });
  return [...urls];
}

export function rewriteImageUrls(markdown, replacements) {
  const mapping = replacements instanceof Map ? replacements : new Map(Object.entries(replacements ?? {}));
  if (!mapping.size || !markdown) return markdown;
  return transformImages(markdown, url => mapping.get(url));
}

function transformImages(markdown, lookup) {
  const tree = fromMarkdown(markdown, { extensions: [gfm()], mdastExtensions: [gfmFromMarkdown()] });
  const definitions = new Map();
  const links = new Set();
  const images = [];
  const edits = [];
  const html = { ignored: null };
  function edit(node, value) {
    edits.push({ start: node.position.start.offset, end: node.position.end.offset, value });
  }

  visit(tree, node => {
    if (node.type === 'html') {
      const value = transformHtml(node.value, html, lookup);
      if (value !== node.value) edit(node, value);
    } else if (!html.ignored) {
      if (node.type === 'image' || node.type === 'imageReference') images.push(node);
      if (node.type === 'linkReference') links.add(node.identifier);
      if (node.type === 'definition' && !definitions.has(node.identifier)) definitions.set(node.identifier, node);
    }
  });

  for (const image of images) {
    const reference = image.type === 'imageReference';
    const destination = reference ? definitions.get(image.identifier) : image;
    if (!destination) continue;
    const url = lookup(destination.url);
    if (!url || url === destination.url) continue;
    // A shared definition also controls an ordinary link. In that case only
    // inline the image, keeping the original link and its definition intact.
    const shared = reference && links.has(image.identifier);
    const replacement = shared
      ? { type: 'image', alt: image.alt, title: destination.title, url }
      : { ...destination, url };
    edit(shared ? image : destination, toMarkdown(replacement, { extensions: [gfmToMarkdown()] }).trimEnd());
    if (reference && !shared) definitions.delete(image.identifier);
  }

  edits.sort((a, b) => b.start - a.start);
  for (const edit of edits) markdown = markdown.slice(0, edit.start) + edit.value + markdown.slice(edit.end);
  return markdown;
}

function transformHtml(value, state, lookup) {
  // Inline HTML may be split across several Markdown nodes. Skip comments
  // and example blocks, and never treat text inside an attribute as src.
  const tags = /<!--[\s\S]*?-->|<(\/?)([a-z][\w:-]*)(?=\s|\/?>)(?:"[^"]*"|'[^']*'|[^'">])*>/gi;
  return value.replace(tags, (tag, closing, name) => {
    if (!name) return tag;
    name = name.toLowerCase();
    if (state.ignored) {
      if (closing && name === state.ignored) state.ignored = null;
      return tag;
    }
    if (closing) return tag;
    if (['pre', 'code', 'script', 'style', 'textarea', 'template'].includes(name)) state.ignored = name;
    if (name !== 'img') return tag;
    let found = false;
    const attributes = /"[^"]*"|'[^']*'|(\s+src\s*=\s*)(?:(["'])([\s\S]*?)\2|([^\s>]+))/gi;
    return tag.replace(attributes, (attribute, prefix, quote, quoted, bare) => {
      if (!prefix || found) return attribute;
      found = true;
      const url = lookup((quoted ?? bare).replace(/&amp;/g, '&'));
      if (!url) return attribute;
      const escaped = url.replace(/&/g, '&amp;').replace(/"/g, '&quot;').replace(/'/g, '&#39;');
      return prefix + (quote || '"') + escaped + (quote || '"');
    });
  });
}

export function restoreDisplayUrls(markdown, replacements) {
  const other = new Map();
  for (const [url, path] of replacements) {
    // Object URLs are generated only for this editor session. Restore even a
    // copied occurrence, without parsing the whole article on every keystroke.
    if (url.startsWith('blob:')) markdown = markdown.split(url).join(path);
    else other.set(url, path);
  }
  return other.size ? rewriteImageUrls(markdown, other) : markdown;
}
