function createOverlayTemplate(base, music = false) {
  const token = /\{\{([^{}]+)\}\}/g;
  const parser = new DOMParser();
  const safeTags = new Set("div section article header footer main aside span p strong b em i small h1 h2 h3 ul ol li br hr img time figure figcaption mark".split(" "));
  const allowed = new Set(["id", "class", "title", "aria-label", "alt", "src", "style"]);

  function conditionals(source, values) {
    const levels = [true];
    let position = 0;
    let output = "";
    for (const match of source.matchAll(token)) {
      if (levels.at(-1)) output += source.slice(position, match.index);
      const key = match[1].trim();
      if (key.startsWith("#if ")) levels.push(levels.at(-1) && Boolean(values[key.slice(4)]));
      else if (key === "/if") levels.pop();
      else if (levels.at(-1)) output += match[0];
      position = match.index + match[0].length;
    }
    return output + (levels.at(-1) ? source.slice(position) : "");
  }

  function build(source, values = {}, fragments = {}, bindings = null) {
    const markup = source.replace(/<!--[\s\S]*?-->/g, "");
    const xml = parser.parseFromString("<root>" + conditionals(markup, values) + "</root>", "application/xml");
    function convert(parent, node) {
      if (node.nodeType === Node.TEXT_NODE) {
        let index = 0;
        for (const match of node.data.matchAll(token)) {
          parent.append(node.data.slice(index, match.index));
          const key = match[1].trim();
          if (Object.hasOwn(fragments, key)) parent.append(fragments[key]());
          else {
            const text = document.createTextNode(String(values[key] ?? ""));
            parent.append(text);
            if (bindings && ["position", "positionMs", "progress"].includes(key))
              bindings.push(next => { const value = String(next[key] ?? ""); if (text.data !== value) text.data = value; });
          }
          index = match.index + match[0].length;
        }
        parent.append(node.data.slice(index));
      } else if (node.nodeType === Node.ELEMENT_NODE && safeTags.has(node.localName) && !node.namespaceURI) {
        const element = document.createElement(node.localName);
        for (const attribute of node.attributes) {
          if (!allowed.has(attribute.name)) continue;
          const value = attribute.value.replace(token, (_, key) => String(values[key.trim()] ?? ""));
          if (attribute.name === "src") {
            if (node.localName === "img" && /^\.\/assets\/[a-z0-9_-]+\.[a-z0-9]{3,5}$/.test(value))
              element.src = base + value.slice(1);
            else if (music && node.localName === "img" && ["{{artworkUrl}}", "{{nextArtworkUrl}}"].includes(attribute.value)) {
              try {
                const url = new URL(value);
                if (url.protocol === "https:" && !url.port && !url.username && !url.password &&
                    (["i.ytimg.com", "yt3.ggpht.com"].includes(url.hostname) || url.hostname.endsWith(".googleusercontent.com"))) {
                  element.referrerPolicy = "no-referrer";
                  element.src = url.href;
                }
              } catch { /* Unknown artwork. */ }
            }
            continue;
          }
          if (attribute.name === "style") {
            const apply = style => {
              const css = style.replace(/\burl\(\s*(['"]?)(\.\/assets\/[a-z0-9_-]+\.[a-z0-9]{3,5})\1\s*\)/gi,
                (_, quote, path) => 'url("' + base + path.slice(1) + '")');
              if (element.style.cssText !== css) element.style.cssText = css;
            };
            apply(value);
            if (bindings && /\{\{\s*progress\s*\}\}/.test(attribute.value))
              bindings.push(next => apply(attribute.value.replace(token, () => String(next.progress))));
            continue;
          }
          element.setAttribute(attribute.name, value);
        }
        for (const child of node.childNodes) convert(element, child);
        parent.append(element);
      }
    }
    const result = document.createDocumentFragment();
    if (xml.documentElement.localName === "root")
      for (const child of xml.documentElement.childNodes) convert(result, child);
    return result;
  }
  return build;
}

function createChatTemplate(base, template, target) {
  const build = createOverlayTemplate(base);
  const layout = build(template.layout);
  const container = layout.querySelector("#messages");
  if (!container) throw new Error("Layout sem #messages.");
  target.replaceChildren(layout);
  return {
    container,
    render(message, fragments) {
      const roles = message.roles ?? [];
      const color = /^#[0-9a-f]{6}$/i.test(message.color ?? "") ? message.color : "";
      const row = document.createElement("div");
      row.className = "template-message";
      if (color) row.style.setProperty("--user-color", color);
      row.append(build(template.message, {
        username: message.name, userId: message.userId, userColor: color, messageText: message.text,
        messageId: message.id, platform: message.platform,
        timestamp: new Date(message.timestamp).toLocaleTimeString("pt-BR"), roles: roles.join(" "),
        isBroadcaster: roles.includes("broadcaster"), isModerator: roles.includes("moderator"),
        isSubscriber: roles.includes("subscriber"), isVip: roles.includes("vip"),
        isFounder: roles.includes("founder"), isOg: roles.includes("og")
      }, fragments));
      return row;
    }
  };
}
