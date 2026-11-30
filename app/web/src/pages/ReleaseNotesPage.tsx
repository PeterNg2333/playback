const releases = [
  {
    // Meeting speakers (65244de..7331048).
    version: "v0.0.4",
    title: "Speaker names in meetings",
    changes: [
      {
        title: "See who is speaking",
        detail:
          "Meeting recordings can label each speaker in the transcript, and you can rename a speaker from their label. Labels need the speaker service, which is not part of the hosted site yet.",
      },
      {
        title: "Remember voices across meetings",
        detail:
          "Remember a voice once and Playback can suggest it in later meetings. Rename it, choose which groups suggest it or forget it in Workspace settings.",
      },
    ],
  },
  {
    // Meeting minutes and Word export merge (203b009).
    version: "v0.0.3",
    title: "Meeting minutes and Word export",
    changes: [
      {
        title: "Choose the notes before recording",
        detail:
          "Pick lecture notes or meeting minutes and set the language. Minutes capture attendees, decisions, open questions and action items with owners and deadlines when available.",
      },
      {
        title: "Draft and refine a Word document",
        detail:
          "Use Export in the notes toolbar to edit the drafting instructions, refine the draft in a saved conversation and download a .docx. Add a Word template to guide the structure and tone.",
      },
      {
        title: "Attach Office files and PDFs",
        detail:
          "Use text from Word, PowerPoint, Excel and PDFs as context. Playback alerts you when the attached text exceeds what the notes can read.",
      },
    ],
  },
  {
    // Browser recording and Cloud Run milestone (64ca505..caaf55a).
    version: "v0.0.2",
    title: "Browser recording and improved notes",
    changes: [
      {
        title: "Record from your browser",
        detail:
          "Capture your microphone and, on supported browsers, shared audio. Playback queues recording chunks locally and retries uploads after a connection drops.",
      },
      {
        title: "Follow notes as the session progresses",
        detail:
          "See quick notes each minute, more detailed notes every five minutes and a polished set of topics after you stop. Your edits and locked note blocks are preserved.",
      },
      {
        title: "Reprocess saved audio",
        detail:
          "Run transcription again on an existing recording. Playback keeps the first pass and maps note citations to the updated transcript.",
      },
    ],
  },
  {
    // Local prototype and follow-up improvements (364e9d4 through 64ca505).
    version: "v0.0.1",
    title: "First Playback prototype",
    changes: [
      {
        title: "Record, transcribe and replay",
        detail:
          "Create a session, record on Windows, follow the live transcript and replay the saved audio.",
      },
      {
        title: "Get AI notes with sources",
        detail:
          "Read automatically generated lecture notes and open citations to find the original passages.",
      },
      {
        title: "Ask questions about a session",
        detail:
          "Ask Playback for answers grounded in the session and return to saved conversations.",
      },
    ],
  },
];

const ReleaseNotesPage = () => (
  <div className="h-full overflow-y-auto">
    <header className="border-b border-line bg-surface">
      <div className="mx-auto flex min-h-14 max-w-5xl items-center justify-between gap-4 px-5 sm:px-8">
        <span className="text-base font-bold tracking-tight">Playback</span>
        <a
          className="rounded-md border border-line px-3 py-2 text-sm font-semibold hover:bg-accent-soft"
          href="/"
        >
          Open workspace
        </a>
      </div>
    </header>
    <main className="mx-auto max-w-5xl px-5 py-8 sm:px-8 sm:py-12">
      <div className="mb-5 rounded-2xl border border-line bg-linear-to-br from-accent-soft via-surface to-pink-soft px-5 py-8 sm:mb-8 sm:px-8 sm:py-10">
        <h1 className="text-3xl font-bold tracking-tight sm:text-4xl">
          Release notes
        </h1>
      </div>
      <div className="grid gap-4 sm:gap-5">
        {releases.map(({ version, title, changes }) => (
          <article
            key={version}
            aria-labelledby={`${version} ${version}-title`}
            className="grid gap-4 rounded-2xl border border-line bg-surface p-5 sm:grid-cols-[6rem_minmax(0,1fr)] sm:gap-5 sm:p-8"
          >
            <span
              id={version}
              className="w-fit self-start rounded-md bg-accent-soft px-2.5 py-1 font-mono text-sm font-semibold text-accent"
            >
              {version}
            </span>
            <div>
              <h2
                id={`${version}-title`}
                className="text-xl font-semibold tracking-tight"
              >
                {title}
              </h2>
              <ul className="mt-4 grid gap-3">
                {changes.map(({ title, detail }) => (
                  <li
                    key={title}
                    className="border-l-2 border-accent-soft pl-3 text-sm leading-relaxed"
                  >
                    <h3 className="font-semibold">{title}</h3>
                    <p className="text-muted">{detail}</p>
                  </li>
                ))}
              </ul>
            </div>
          </article>
        ))}
      </div>
    </main>
  </div>
);

export { ReleaseNotesPage };
