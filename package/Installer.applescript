-- The only Finder window controlled is the new, uniquely mounted staging volume.
on run argv
    set rootPath to item 1 of argv
    set volumeFolder to (POSIX file rootPath) as alias
    set pictureFile to (POSIX file (rootPath & "/.background/install.png")) as alias
    tell application "Finder"
        open volumeFolder
        set imageWindow to container window of volumeFolder
        set current view of imageWindow to icon view
        set toolbar visible of imageWindow to false
        set statusbar visible of imageWindow to false
        set bounds of imageWindow to {140, 120, 740, 508}
        set opts to icon view options of imageWindow
        set arrangement of opts to not arranged
        set icon size of opts to 104
        set text size of opts to 13
        set background picture of opts to pictureFile
        set position of item "DeskBridge Mac.app" of volumeFolder to {148, 190}
        set position of item "Applications" of volumeFolder to {452, 190}
        update volumeFolder without registering applications
        delay 2
        set appPoint to position of item "DeskBridge Mac.app" of volumeFolder
        set aliasPoint to position of item "Applications" of volumeFolder
        close imageWindow
        if (item 1 of appPoint) > 230 or (item 1 of aliasPoint) < 370 then error "Unexpected installer icon positions"
        if (item 2 of appPoint) < 125 or (item 2 of appPoint) > 225 then error "Application icon outside installer"
        if (item 2 of aliasPoint) < 125 or (item 2 of aliasPoint) > 225 then error "Applications icon outside installer"
    end tell
end run
