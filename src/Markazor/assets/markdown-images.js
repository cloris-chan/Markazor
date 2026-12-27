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
  const references = new Set();
  visit(tree, node => { if (node.type === 'imageReference') references.add(node.identifier); });
  const edits = [];
  visit(tree, node => {
    let value;
    if (node.type === 'image' || (node.type === 'definition' && references.has(node.identifier))) {
      const url = lookup(node.url);
      if (url && url !== node.url) value = toMarkdown({ ...node, url }, { extensions: [gfmToMarkdown()] }).trimEnd();
    } else if (node.type === 'html') {
      value = node.value.replace(/<!--[\s\S]*?-->|<(pre|code)\b[^>]*>[\s\S]*?<\/\1\s*>|<img\b(?:"[^"]*"|'[^']*'|[^'">])*>/gi, tag =>
        !/^<img\b/i.test(tag) ? tag : tag.replace(/(\s+src\s*=\s*)(?:(["'])(.*?)\2|([^\s>]+))/i, (attribute, prefix, quote, quoted, bare) => {
          const url = lookup((quoted ?? bare).replace(/&amp;/g, '&'));
          return url ? `${prefix}${quote || '"'}${url.replace(/&/g, '&amp;').replace(/"/g, '&quot;')}${quote || '"'}` : attribute;
        }));
      if (value === node.value) value = undefined;
    }
    if (value !== undefined) edits.push({ start: node.position.start.offset, end: node.position.end.offset, value });
  });
  edits.sort((a, b) => b.start - a.start);
  for (const edit of edits) markdown = markdown.slice(0, edit.start) + edit.value + markdown.slice(edit.end);
  return markdown;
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
