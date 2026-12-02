# DVDs with their menus

Put a DVD's `.iso`, or its `VIDEO_TS` folder, in the film's folder in a Movies library and **Play** opens the disc's
own menu in the browser: the buttons, the sound and subtitle choices, the extras. The warnings and trailers at the
start are skipped.

```
Films/
  Blade Runner (1982)/
    Blade Runner (1982).iso
  Sintel (2010)/
    VIDEO_TS/
      VIDEO_TS.IFO
      VTS_01_1.VOB
      …
```

- The copy must be **decrypted**: made with `dvdbackup -M`, MakeMKV's backup or similar. An encrypted copy shows
  under Needs attention.
- Use the menu with the mouse, a tap, the arrow keys and Enter, or a remote or controller. **M** goes to the main
  menu, Escape leaves.
- The film itself plays in the normal player, with its resume point and Continue watching. The disc's other titles
  (extras, episodes) are in the film's Extras row.
- The disc remembers where you were: its own **Resume** button works next time.
- A DVD next to a rip of the same film is a second version of it.

Blu-rays aren't supported.
