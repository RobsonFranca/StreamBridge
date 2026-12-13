const appDialogs = (() => {
  let nextId = 0;

  function ask(message, { title = "Confirmar ação", accept = "Confirmar", input, check } = {}) {
    const dialog = document.createElement("dialog");
    dialog.className = "overlay-dialog app-dialog";
    dialog.innerHTML = `<form method="dialog">
      <h2></h2><p class="app-dialog-message"></p>
      <div class="app-dialog-fields"></div>
      <div class="action-row app-dialog-actions">
        <button type="button" class="secondary" data-cancel>Cancelar</button>
        <button type="submit" value="accept" data-accept></button>
      </div>
    </form>`;
    const heading = dialog.querySelector("h2");
    heading.id = "app-dialog-title-" + ++nextId;
    heading.textContent = title;
    dialog.setAttribute("aria-labelledby", heading.id);
    const detail = dialog.querySelector(".app-dialog-message");
    detail.id = heading.id + "-description";
    detail.textContent = message;
    detail.hidden = !message;
    if (message) dialog.setAttribute("aria-describedby", detail.id);
    const fields = dialog.querySelector(".app-dialog-fields");
    let text, checkbox;
    if (input) {
      const label = document.createElement("label");
      label.className = "module-field";
      label.textContent = input.label;
      text = document.createElement("input");
      text.type = input.type ?? "text";
      text.value = input.value ?? "";
      text.required = input.required === true;
      if (input.maxLength) text.maxLength = input.maxLength;
      if (input.min != null) text.min = input.min;
      if (input.max != null) text.max = input.max;
      label.append(text);
      fields.append(label);
    }
    if (check) {
      const label = document.createElement("label");
      label.className = "check-field";
      checkbox = document.createElement("input");
      checkbox.type = "checkbox";
      label.append(checkbox, check);
      fields.append(label);
    }
    const cancel = dialog.querySelector("[data-cancel]");
    dialog.querySelector("[data-accept]").textContent = accept;
    cancel.onclick = () => dialog.close();
    const previousFocus = document.activeElement;
    document.body.append(dialog);
    return new Promise(resolve => {
      dialog.addEventListener("close", () => {
        const result = dialog.returnValue === "accept"
          ? { value: text?.value.trim() ?? "", checked: checkbox?.checked ?? false } : null;
        dialog.remove();
        if (previousFocus instanceof HTMLElement && previousFocus.isConnected) previousFocus.focus();
        resolve(result);
      }, { once: true });
      dialog.showModal();
      if (text) { text.focus(); if (text.type === "text") text.select(); }
      else cancel.focus();
    });
  }

  return {
    ask,
    async confirm(message, options) { return Boolean(await ask(message, options)); },
    async prompt(label, options = {}) {
      const { title = "Informar dados", accept = "Confirmar", ...input } = options;
      const result = await ask("", { title, accept, input: { ...input, label } });
      return result?.value ?? null;
    }
  };
})();

