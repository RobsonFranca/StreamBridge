const streamBridgeVersion = (() => {
  const pattern = /^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$/;
  const numeric = /^\d+$/;
  let manifest;

  function parse(value) {
    const match = typeof value === "string" && value.length <= 128 ? pattern.exec(value) : null;
    if (!match || match[0] !== value) throw new Error("Versão SemVer inválida.");
    const pre = match[4]?.split(".") ?? [];
    if (pre.some(part => /^0\d+$/.test(part))) throw new Error("Versão SemVer inválida.");
    return { core: match.slice(1, 4), pre };
  }

  function compare(a, b) {
    const left = parse(a), right = parse(b);
    const lex = (x, y) => x < y ? -1 : x > y ? 1 : 0;
    const numbers = (x, y) => lex(x.length, y.length) || lex(x, y);
    for (let i = 0; i < 3; i++) {
      const order = numbers(left.core[i], right.core[i]);
      if (order) return order;
    }
    if (!left.pre.length || !right.pre.length) return lex(Number(!left.pre.length), Number(!right.pre.length));
    for (let i = 0; i < Math.min(left.pre.length, right.pre.length); i++) {
      const x = left.pre[i], y = right.pre[i];
      const xNumber = numeric.test(x), yNumber = numeric.test(y);
      const order = xNumber && yNumber ? numbers(x, y) : xNumber !== yNumber ? lex(Number(yNumber), Number(xNumber)) : lex(x, y);
      if (order) return order;
    }
    return lex(left.pre.length, right.pre.length);
  }

  function load() {
    return manifest ??= (async () => {
      const response = await fetch(new URL("version.json", document.baseURI), { cache: "no-cache" });
      if (!response.ok) throw new Error("Metadados da interface Web indisponíveis.");
      const info = await response.json();
      parse(info?.version);
      parse(info?.minimumDesktopVersion);
      if (!Number.isSafeInteger(info.protocolVersion) || info.protocolVersion < 1)
        throw new Error("Protocolo exigido pela interface Web inválido.");
      return Object.freeze({ version: info.version, minimumDesktopVersion: info.minimumDesktopVersion,
        protocolVersion: info.protocolVersion });
    })();
  }

  return { load, compare };
})();
