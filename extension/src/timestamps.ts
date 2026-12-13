// Время сообщений: Instagram ставит в ленте разделители с датой перед группой сообщений
// («May 29, 2026, 11:23 PM», «Yesterday 9:41 PM», «Sat 9:41 PM», «9:41 PM»).
// Время сообщения = время ближайшего разделителя выше (начало группы) — для «тишины в чате» этого достаточно.

const MONTHS = ['jan', 'feb', 'mar', 'apr', 'may', 'jun', 'jul', 'aug', 'sep', 'oct', 'nov', 'dec'];
const DAYS = ['sun', 'mon', 'tue', 'wed', 'thu', 'fri', 'sat'];
const MONTH = '(jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)[a-z]*\\.?';
const DAY = '(sun|mon|tue|wed|thu|fri|sat)[a-z]*\\.?';
const TIME = '(\\d{1,2}):(\\d{2})(?:\\s*([ap])\\.?m\\.?)?';

/** Весь текст разделителя целиком — чтобы не принять за дату текст сообщения. */
const STAMP = new RegExp(
  `^(?:${MONTH}\\s+(\\d{1,2})(?:,?\\s+(\\d{4}))?,?\\s+|(\\d{1,2})\\s+${MONTH}(?:\\s+(\\d{4}))?,?\\s+|(today|yesterday),?\\s+|${DAY},?\\s+)?(?:at\\s+)?${TIME}$`,
);

/** Разбор текста разделителя в локальном часовом поясе браузера. null — не разделитель. */
export function parseStamp(text: string, now = new Date()): Date | null {
  const t = text.replace(/[  ]/g, ' ').replace(/\s+/g, ' ').trim().toLowerCase();
  if (t.length > 40) return null;
  const m = STAMP.exec(t);
  if (!m) return null;
  const [, mon1, day1, year1, day2, mon2, year2, rel, wd, hh, mm, ap] = m;
  let h = Number(hh);
  if (h > 23 || Number(mm) > 59) return null;
  if (ap === 'p' && h < 12) h += 12;
  if (ap === 'a' && h === 12) h = 0;

  const d = new Date(now.getFullYear(), now.getMonth(), now.getDate());
  let yearGiven = true;
  if (mon1 || mon2) {
    const year = year1 ?? year2;
    yearGiven = !!year;
    d.setFullYear(year ? Number(year) : now.getFullYear(), MONTHS.indexOf((mon1 ?? mon2)!.slice(0, 3)), Number(day1 ?? day2));
  } else if (rel === 'yesterday') {
    d.setDate(d.getDate() - 1);
  } else if (wd) {
    d.setDate(d.getDate() - (((now.getDay() - DAYS.indexOf(wd.slice(0, 3)) + 7) % 7) || 7));
  }
  d.setHours(h, Number(mm), 0, 0);
  // «May 29» без года в будущем — значит, прошлый год.
  if (!yearGiven && d.getTime() > now.getTime() + 86_400_000) d.setFullYear(d.getFullYear() - 1);
  return d;
}
