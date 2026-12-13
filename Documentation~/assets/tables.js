(() => {
  "use strict"
  // Preserve the table roles when narrow screens use block and flex boxes.
  const prepare = table => {
    const viewport = table.closest(".md-typeset__scrollwrap")
    const columns = table.tHead?.rows[0]?.cells.length
    if (!viewport || table.closest(".dx-api") || table.classList.length ||
        table.tHead?.rows.length !== 1 || (columns !== 2 && columns !== 3) ||
        table.querySelector("[colspan], [rowspan]")) return

    viewport.classList.add("dx-table")
    table.setAttribute("role", "table")
    for (const [selector, role] of [
      ["thead, tbody", "rowgroup"], ["tr", "row"], ["th", "columnheader"], ["td", "cell"]
    ]) {
      for (const element of table.querySelectorAll(selector)) element.setAttribute("role", role)
    }
  }

  // Material wraps tables after the page loads. Observe the table itself so
  // the keyboard target also follows zoom, rotation and late font loads.
  const update = table => {
    const viewport = table.closest(".md-typeset__scrollwrap")
    if (!viewport) return
    if (viewport.scrollWidth <= viewport.clientWidth) {
      viewport.removeAttribute("tabindex")
      viewport.removeAttribute("role")
      viewport.removeAttribute("aria-label")
      return
    }
    const columns = Array.from(table.querySelectorAll("thead th"), cell => cell.textContent.trim())
    viewport.tabIndex = 0
    viewport.setAttribute("role", "region")
    viewport.setAttribute("aria-label", columns.join(", ") || "Scrollable table")
  }
  window.addEventListener("load", () => {
    const tables = document.querySelectorAll(".md-typeset table")
    if (!tables.length) return
    tables.forEach(prepare)
    const refresh = () => tables.forEach(update)
    refresh()
    if ("ResizeObserver" in window) {
      const observer = new ResizeObserver(refresh)
      for (const table of tables) {
        observer.observe(table)
        observer.observe(table.closest(".md-typeset"))
      }
    } else {
      window.addEventListener("resize", refresh)
    }
  })
})()
