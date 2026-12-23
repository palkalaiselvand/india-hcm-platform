/** One line weight, always beside a word unless the button has a spoken label. Paths come from the guideline. */
const PATHS = {
  check: "M5 12.5 10 17.5 19 7",
  rupee: "M6 4h12M6 9h12M6 4h4a5 5 0 0 1 0 10H6l8 7",
  next: "M9 5l7 7-7 7",
  back: "M15 5l-7 7 7 7",
  down: "M5 9l7 7 7-7",
  calendar: "M4 5h16v16H4zM4 10h16M8 3v4M16 3v4",
  warning: "M12 3 2 20h20zM12 10v4M12 17h.01",
  download: "M12 4v11M7 11l5 5 5-5M4 20h16",
  upload: "M12 20V8M7 12l5-5 5 5M4 4h16",
  more: "M5 12h.01M12 12h.01M19 12h.01",
  receipt: "M5 3h14v18l-3-2-2 2-2-2-2 2-2-2-3 2zM9 8h6M9 12h6",
  plus: "M12 5v14M5 12h14",
  close: "M6 6l12 12M18 6 6 18",
  search: "M11 18a7 7 0 1 0 0-14 7 7 0 0 0 0 14zM16 16l5 5",
  home: "M3 11 12 3l9 8v9a1 1 0 0 1-1 1h-5v-7H9v7H4a1 1 0 0 1-1-1z",
  people: "M9 11a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM2 21v-1a6 6 0 0 1 6-6h2a6 6 0 0 1 6 6v1M16 3.5a4 4 0 0 1 0 7M18 14.5a6 6 0 0 1 4 5.5v1",
  joiner: "M9 11a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM2 21v-1a6 6 0 0 1 6-6h2a6 6 0 0 1 6 6v1M19 8v6M16 11h6",
  person: "M12 12a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM4 21v-1a7 7 0 0 1 7-7h2a7 7 0 0 1 7 7v1",
  info: "M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM12 11v5M12 8h.01",
  document: "M6 3h8l5 5v13H6zM14 3v5h5M9 13h6M9 17h6",
  eye: "M2 12s4-7 10-7 10 7 10 7-4 7-10 7S2 12 2 12zM12 15a3 3 0 1 0 0-6 3 3 0 0 0 0 6z",
  bell: "M6 16V11a6 6 0 0 1 12 0v5l2 2H4zM10 21h4",
  clock: "M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM12 7v5l3 2",
  message: "M4 4h16v12H9l-5 4z",
  edit: "M4 20h4L20 8l-4-4L4 16z",
  shield: "M12 3 4 6v6c0 5 3.5 8 8 9 4.5-1 8-4 8-9V6zM9 12l2 2 4-4",
  card: "M3 6h18v13H3zM3 11h18M7 15h4",
  key: "M8 20a5 5 0 1 0 0-10 5 5 0 0 0 0 10zM11.5 11.5 20 3M17 6l3 3M14 9l2 2",
  lock: "M5 11h14v10H5zM8 11V8a4 4 0 0 1 8 0v3",
  scales: "M12 3v18M5 7h14M5 7l-3 7h6zM19 7l-3 7h6zM8 21h8",
  target: "M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM12 16a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM12 12h.01",
  laptop: "M5 5h14v11H5zM2 20h20",
  plug: "M9 3v5M15 3v5M6 8h12v3a6 6 0 0 1-12 0zM12 17v4",
  bin: "M4 7h16M9 7V4h6v3M6 7l1 14h10l1-14",
  filter: "M4 6h16M7 12h10M10 18h4",
  gift: "M4 11h16v10H4zM3 7h18v4H3zM12 7v14M12 7c-5 0-5-4-2.5-4S12 7 12 7s0-4 2.5-4S17 7 12 7",
  approvals: "M4 4h16v16H4zM8 12l3 3 5-6",
  briefcase: "M3 8h18v12H3zM9 8V5h6v3M3 13h18",
  settings: "M12 15a3 3 0 1 0 0-6 3 3 0 0 0 0 6zM12 2v4M12 18v4M2 12h4M18 12h4M5 5l2.8 2.8M16.2 16.2 19 19M5 19l2.8-2.8M16.2 7.8 19 5",
  chart: "M4 20V10M10 20V4M16 20v-7M21 20H3",
  working: "M12 3a9 9 0 1 1-9 9",
} as const;

export type IconName = keyof typeof PATHS;

export function Icon({ name, size = 20, className }: { name: IconName; size?: number; className?: string }) {
  return (
    <svg aria-hidden="true" className={className} width={size} height={size} viewBox="0 0 24 24" fill="none" stroke="currentColor"
      strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" style={{ flex: "0 0 auto" }}>
      <path d={PATHS[name]} />
    </svg>
  );
}

export function Logo({ large }: { large?: boolean }) {
  return <span className={large ? "logo s44" : "logo"}><Icon name="rupee" size={22} /></span>;
}
