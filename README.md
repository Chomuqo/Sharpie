# Sharpie

Dalamud plugin that stamps a nearby player's skin on your client. Nearby PlayerSync pairs who also run Sharpie can see the stamp. Nothing is written to Penumbra and nothing is sent to the game server.

## Install

1. Open Dalamud settings with `/xlsettings`.
2. Open the Experimental tab.
3. Under Custom Plugin Repositories, add:

```
https://raw.githubusercontent.com/Chomuqo/Sharpie/main/pluginmaster.json
```

4. Save, then open `/xlplugins` and install Sharpie.

## Use

`/sharpie` opens the stamp window. Draw on the canvas, click Stamp, then click the body. You can place more than one mark. Undo last removes the newest one.

Clear all on yourself removes every mark on your skin. Clear all on someone else removes only the marks you put on them.

Both people need Sharpie, and PlayerSync needs to be syncing you with each other. The footer has to say a Sharpie pair is linked before the other person can see the stamp. Clear puts the original skin back.
