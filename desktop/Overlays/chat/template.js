function createOverlayTemplate(base, music = false) {
  const token = /\{\{([^{}]+)\}\}/g;
  const html = "http://www.w3.org/1999/xhtml";
  const svg = "http://www.w3.org/2000/svg";
  const safeTags = new Set(("div section article header footer main aside nav span p strong b em i small big h1 h2 h3 h4 h5 h6 " +
    "ul ol li dl dt dd br hr img time figure figcaption mark blockquote q cite abbr address code pre samp kbd var sub sup " +
    "s u ins del bdi bdo wbr ruby rt rp table caption colgroup col thead tbody tfoot tr th td details summary meter progress style").split(" "));
  const svgTags = new Set(("svg g defs symbol use title desc path rect circle ellipse line polyline polygon text tspan textpath " +
    "clippath mask pattern marker lineargradient radialgradient stop filter image style feblend fecolormatrix fecomponenttransfer " +
    "fecomposite feconvolvematrix fediffuselighting fedisplacementmap fedistantlight fedropshadow feflood fefunca fefuncb fefuncg " +
    "fefuncr fegaussianblur femerge femergenode femorphology feoffset fepointlight fespecularlighting fespotlight fetile feturbulence").split(" "));
  const blocked = new Set(("action background cite codebase data formaction href longdesc manifest ping poster profile src " +
    "srcdoc srcset target usemap xlink:href is autofocus").split(" "));
  const svgLinks = new Set(["image", "use", "textpath", "lineargradient", "radialgradient", "pattern"]);

  function assetImage(value) {
    value = value.trim();
    if (/^data:image\/(?:png|jpeg|gif|webp|avif|svg\+xml)[;,]/i.test(value)) return value;
    if (!/^(?:\.\/)?assets\/[a-z0-9_./-]+(?:#[^\s]*)?$/i.test(value)) return null;
    const root = location.origin + base + "/assets/";
    const url = new URL(value, location.origin + base + "/");
    if (url.href.startsWith(root) && /\.(?:png|jpe?g|gif|webp|avif|svg)$/i.test(url.pathname)) return url.href;
    return null;
  }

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
    const parsed = document.createElement("template");
    parsed.innerHTML = conditionals(markup, values);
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
      } else if (node.nodeType === Node.ELEMENT_NODE) {
        const name = node.localName.toLowerCase();
        const isSvg = node.namespaceURI === svg;
        if (!(isSvg ? svgTags.has(name) : node.namespaceURI === html && safeTags.has(name))) return;
        const element = isSvg ? document.createElementNS(svg, node.localName) : document.createElement(name);
        if (name === "style") {
          element.textContent = node.textContent;
          parent.append(element);
          return;
        }
        for (const attribute of node.attributes) {
          const attr = attribute.name.toLowerCase();
          if (attr.startsWith("on")) continue;
          const value = attribute.value.replace(token, (_, key) => String(values[key.trim()] ?? ""));
          if (attr === "src" && name === "img" && !isSvg) {
            const local = assetImage(value);
            if (local) element.src = local;
            else if (music && ["{{artworkUrl}}", "{{nextArtworkUrl}}"].includes(attribute.value)) {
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
          if (isSvg && ["href", "xlink:href"].includes(attr) && svgLinks.has(name)) {
            const url = value.startsWith("#") ? value : name === "image" ? assetImage(value) : null;
            if (url) {
              if (attr === "xlink:href") element.setAttributeNS("http://www.w3.org/1999/xlink", attr, url);
              else element.setAttribute("href", url);
            }
            continue;
          }
          if (blocked.has(attr) || attr.includes(":") || attribute.namespaceURI) continue;
          if (attr === "style") {
            const apply = style => {
              if (element.getAttribute("style") !== style) element.setAttribute("style", style);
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
    for (const child of parsed.content.childNodes) convert(result, child);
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
