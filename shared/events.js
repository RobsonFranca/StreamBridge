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

