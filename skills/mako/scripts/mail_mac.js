// 0124: lê a caixa de entrada do app Mail (todas as contas) — só leitura, em lote (uma chamada por propriedade).
function run(argv) {
  const Mail = Application('Mail');
  const cmd = argv[0];
  if (cmd === 'read') {
    const id = parseInt(argv[1], 10);
    for (const acc of Mail.accounts()) {
      let box;
      try { box = acc.mailboxes.byName('INBOX'); box.name(); } catch (e) { try { box = acc.mailboxes()[0]; } catch (e2) { continue; } }
      const hit = box.messages.whose({ id: id })();
      if (hit.length) {
        const m = hit[0];
        const text = (m.content() || '').slice(0, 6000);
        return JSON.stringify({ id: id, subject: m.subject(), from: m.sender(), date: m.dateReceived().toISOString(), text: text });
      }
    }
    return JSON.stringify({ error: 'e-mail não encontrado' });
  }
  const n = Math.max(1, Math.min(100, parseInt(argv[1] || '20', 10)));
  const q = (argv[2] || '').toLowerCase();
  const out = [];
  const msgs = Mail.inbox.messages;
  let ids, subj, from, date, read;
  try { ids = msgs.id(); subj = msgs.subject(); from = msgs.sender(); date = msgs.dateReceived(); read = msgs.readStatus(); }
  catch (e) { return JSON.stringify({ error: String(e) }); }
  for (let i = 0; i < ids.length; i++) {
    const s = subj[i] || '', f = from[i] || '';
    if (q && !(s.toLowerCase().includes(q) || f.toLowerCase().includes(q))) continue;
    out.push({ id: ids[i], subject: s, from: f, date: date[i] instanceof Date ? date[i].toISOString() : null, unread: !read[i] });
  }
  out.sort((a, b) => (b.date || '').localeCompare(a.date || ''));
  return JSON.stringify(out.slice(0, n));
}
