function createSource(label) {
  return {
    label,
    status: "idle",
    channel: "",
    socket: null,
    timeout: null,
    attempt: 0,
    requestController: null
  };
}

function clearTimeoutFor(source) {
  if (source.timeout !== null) {
    window.clearTimeout(source.timeout);
    source.timeout = null;
  }
}

function chatEventCount(value) {
  const count = /^(?:0|[1-9]\d*)$/.test(String(value)) ? Number(value) : 0;
  return Number.isSafeInteger(count) && count > 0 ? count : 0;
}

function formatChatEventCount(count, singular, plural) {
  return count + " " + (count === 1 ? singular : plural);
}
