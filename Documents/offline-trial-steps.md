# The offline unlock trial: steps

**What it answers:** does a passkey (a fingerprint, a face or a PIN) open saved text on a real device with no connection? Offline
mode is built only on what works here (`Documents/specs/3.10-offline-mode.md`, PR 4).

The trial holds no record and sends nothing. Type nothing real in it.

- [Windows 11 laptop](#windows-11-laptop): runs on the laptop itself. Nothing is deployed.
- [iPhone](#iphone): needs the demo site with the trial switched on.
- [Send back the results](#send-back-the-results)

## Windows 11 laptop

### A. Check the laptop

1. Press the Windows key, type `winver`, press Enter.
   **Look for:** OS Build 26100.7840 or higher, or 26200.7840 or higher. If it is lower, run Windows Update first.
2. Open Edge, then the three dots, **Help and feedback**, **About Microsoft Edge**.
   **Look for:** version 147 or higher.
3. Open **Settings**, **Accounts**, **Sign-in options**.
   **Look for:** a PIN, a fingerprint or a face is set up under Windows Hello.
4. Have your phone ready, with an authenticator app (the one you use for two-step sign-in, or Microsoft or Google Authenticator).

### B. Start the trial

1. Press the Windows key, type `PowerShell`, press Enter.
2. Paste this and press Enter:
   `git clone https://github.com/jneb170/Authority.Records.git "$HOME\offline-trial"`
   If a window asks you to sign in to GitHub, sign in with your browser. If PowerShell says that `git` is not recognized, run
   `winget install Git.Git`, close PowerShell, and start again at step 1.
3. Paste this and press Enter:
   `cd "$HOME\offline-trial"`
4. Paste this and press Enter:
   `powershell -ExecutionPolicy Bypass -File scripts\run-offline-trial.ps1`
   **Look for:** a green line that starts with `Ready:`. The first time takes several minutes.
   If it says that something is missing, run the line it shows, close PowerShell, and start again at step 1, without step 2.
5. Leave this window open. It is the app.

### C. With the connection on

1. In Edge, open `http://localhost:8080/app/offline-trial` (the word `localhost`, not numbers).
2. Press **Sign in as an administrator** and sign in with `admin@demo.authorityrecords.dev` and `Orchard-Signal-Basalt-3`.
3. Press **Set up two-step sign-in** and sign in there again, with the same two.
4. Scan the picture with your authenticator app, type its code, and press **Turn on two-step sign-in**.
5. Press **I've saved my codes, continue**.
   **Look for:** you are back on the trial's page.
6. Under **Before you set up: the idle clock**, press **Open this page again**.
   **Look for:** "counted as activity".
7. Press **Set up this device**.
   **Look for:** "1. Make a passkey" appears.
8. Leave **This device** chosen and press **Make the passkey**. Windows asks for your finger, face or PIN.
   If the browser first asks where to save the passkey, choose **Windows Hello**, not a password manager.
   **Look for:** a green box, "The passkey was made".
9. Type a sentence under step 2 of the page and press **Lock it**. Windows asks again.
10. Press **Unlock**. Windows asks again.
    **Look for:** your sentence, and a green box, "Unlocked".
11. Under **4. The idle clock**, press **Open this page again**.
    **Look for:** "with the app's worker counted as activity".

### D. With no connection (this is the test)

1. Switch on airplane mode (Windows key + A).
2. Close the PowerShell window. The app has now stopped.
3. Close every Edge window.
4. Open Edge and open `http://localhost:8080/app/offline-trial`.
   **Look for:** the page opens, and "Server" says "can't be reached".
5. Press **Unlock**.
   **Look for:** your sentence.
6. Restart the laptop. Leave airplane mode on.
7. Open the same address in Edge, tick **I restarted the device since the last unlock**, and press **Unlock**.
   **Look for:** your sentence.
8. Press **Copy the results** and paste them into Notepad.
9. Switch airplane mode off.

If a step does something else, go on with the next one. The page writes down what happened, and a failure is an answer too, also
when **Set up this device** fails: the results are at the bottom of the page from the start.

### E. More, if you have the time

Each stands alone. To start the app again: PowerShell, then `cd "$HOME\offline-trial"`, then
`powershell -ExecutionPolicy Bypass -File scripts\run-offline-trial.ps1 -NoBuild`

1. **Chrome:** do C and D again in Chrome (three dots, Help, About Google Chrome: version 147 or higher). This time the sign-in
   asks for a code from your authenticator app in place of steps 3 to 5 of C.
2. **A USB security key:** choose **A USB security key** in step 1 of the page, then lock, unlock, and do D.
3. **A phone:** choose **A phone or tablet, by QR code**, then lock and unlock, and do D. It is expected to fail with no connection.
4. **As an app:** in Edge, three dots, **More tools**, **Apps**, **Install this site as an app**. Open it from the Start menu and do D.
5. **A second Windows account:** leave the app running, press Ctrl+Alt+Delete, **Switch user**, sign in to Windows with another
   account and open the page.
   **Look for:** no sentence and no passkey of yours.
6. **Clear on exit:** in Edge, **Settings**, **Privacy, search, and services**, **Clear browsing data on close**, switch on
   **Cookies and other site data**. Close Edge and open the page.
   **Look for:** whether the page asks to be set up again. Switch the setting off afterwards.
7. **A private window:** in Edge, press Ctrl+Shift+N, open the page there and do C from step 7, if the page lets you. Copy the
   results before you close the window.
8. **One Windows account for two people:** only if somebody else also has a finger or a face set up in your Windows account. Have
   them press **Unlock**.
   **Look for:** whether your sentence opens for them. It is expected to.

### F. Clean up, after the results are sent

1. On the trial page, press **Remove the trial from this device**. Do this in each browser, installed app and Windows account you used.
2. Open **Settings**, **Accounts**, **Passkeys**, find `localhost`, and delete it. Do this in each Windows account you used.
3. If the app still runs, close its PowerShell window. Open a new one.
4. Paste these two lines, one after the other:
   `cd "$HOME\offline-trial"`
   `powershell -ExecutionPolicy Bypass -File scripts\run-offline-trial.ps1 -Remove`
   **Look for:** "Removed".
5. Paste this: `cd $HOME; Remove-Item -Recurse -Force "$HOME\offline-trial"`
6. Delete the new entry from your authenticator app.

## iPhone

**First:** the demo site needs a deploy with the trial switched on. That happens only when the owner asks for it.

### A. Check the phone

1. **Settings**, **General**, **About**. **Look for:** iOS 18.4 or higher.
2. **Settings**, your name, **iCloud**, **Passwords**. **Look for:** it is on.

### B. Put it on the Home Screen

1. In Safari, open `https://authorityrecords.dev/app/offline-trial`. Don't sign in here.
2. Press the Share button, then **Add to Home Screen**, then **Add**. If it asks, leave **Open as Web App** on.
   **Look for:** an icon named "AR trial".
3. Open it from the icon and stay in it: Safari's own tab keeps a separate store.
   **Look for:** "Opened as" says "the installed app".

### C. With the connection on

1. Press **Sign in as an administrator** and sign in as the demo's administrator, with your authenticator's code.
   **Look for:** you are back on the trial's page.
2. Do the page's steps in order: the idle clock, **Set up this device**, **Make the passkey**, **Lock it**, **Unlock**, and
   **Open this page again** under step 4.
   **Look for:** your sentence, and "Unlocked".

### D. With no connection (this is the test)

1. Switch on airplane mode, and switch Wi-Fi off too.
2. Swipe the app away.
3. Open it from the icon. **Look for:** "Server" says "can't be reached".
4. Press **Unlock**. **Look for:** your sentence.
5. Restart the phone. Leave airplane mode on.
6. Open it from the icon, tick **I restarted the device since the last unlock**, and press **Unlock**.
   **Look for:** your sentence.
7. Press **Copy the results** and paste them into Notes.
8. Switch airplane mode off.

### E. Clean up, after the results are sent

1. On the page, press **Remove the trial from this device**.
2. Open the **Passwords** app, **Passkeys**, and delete the one named "Offline trial".
3. Delete the icon from the Home Screen.

## Send back the results

Paste into the project's thread, once for each device and browser:

1. The text from **Copy the results**. It names the browser and the system, and no person. It holds neither your sentence nor any key.
2. What the prompt looked like with no connection, in a few words. A photo is even better.
3. Anything that surprised you.
