function initializePrivateNotes() {
  const key = "chatLive.privateNotes.v1";
  const panel = document.getElementById("private-notes");
  const summary = panel.querySelector("summary");
  const count = summary.querySelector(".private-note-count");
  const list = document.getElementById("private-note-list");
  const reader = document.getElementById("private-note-reader");
  const readerAuthor = document.getElementById("private-note-reader-author");
  const readerText = document.getElementById("private-note-reader-text");
  const messages = document.getElementById("messages");
  let notes = [];
  try {
    const saved = JSON.parse(localStorage.getItem(key));
    if (Array.isArray(saved)) {
      notes = saved.filter(note => note && typeof note.id === "string" && typeof note.text === "string" &&
        note.text.trim() && typeof note.author === "string" && ["twitch", "kick"].includes(note.platform));
    }
  } catch {
    // Notes remain usable when local storage is unavailable.
  }

  function save() {
    try {
      localStorage.setItem(key, JSON.stringify(notes));
    } catch {
      // Keep the current notes in memory for this session.
    }
  }

  function refreshPanel() {
    panel.hidden = notes.length === 0;
    const unread = notes.filter(note => note.unread === true).length;
    panel.dataset.unread = String(unread > 0);
    count.textContent = unread ? `${unread} ${unread === 1 ? "nova" : "novas"}` : String(notes.length);
    if (panel.hidden) panel.open = false;
  }

  panel.addEventListener("toggle", refreshPanel);

  function render(note) {
    const item = document.createElement("li");
    const body = document.createElement("div");
    const author = document.createElement("span");
    const text = document.createElement("p");
    const read = document.createElement("button");
    const dismiss = document.createElement("button");
    item.dataset.unread = String(note.unread === true);
    author.className = "hint";
    author.textContent = note.author + " · " + (note.platform === "twitch" ? "Twitch" : "Kick");
    text.textContent = note.text;
    read.type = "button";
    read.className = "private-note-read";
    read.textContent = "Ver nota";
    read.setAttribute("aria-haspopup", "dialog");
    read.setAttribute("aria-controls", reader.id);
    read.addEventListener("click", () => {
      readerAuthor.textContent = author.textContent;
      readerText.textContent = note.text;
      reader.showModal();
      if (note.unread === true) {
        note.unread = false;
        item.dataset.unread = "false";
        save();
        refreshPanel();
      }
    });
    dismiss.type = "button";
    dismiss.className = "private-note-dismiss";
    dismiss.textContent = "×";
    dismiss.setAttribute("aria-label", "Dispensar anotação de " + note.author);
    dismiss.addEventListener("click", () => {
      notes = notes.filter(entry => entry !== note);
      const next = item.nextElementSibling ?? item.previousElementSibling;
      item.remove();
      save();
      refreshPanel();
      (next?.querySelector(".private-note-dismiss") ?? (panel.hidden ? messages : summary)).focus();
    });
    body.append(author, text, read);
    item.append(body, dismiss);
    list.prepend(item);
  }

  for (const note of notes) render(note);
  refreshPanel();
  return ({ eventKey, argumentText, author, platform }) => {
    if (notes.some(note => note.id === eventKey)) return;
    const note = { id: eventKey, text: argumentText, author, platform, unread: true };
    notes.push(note);
    render(note);
    save();
    refreshPanel();
  };
}
