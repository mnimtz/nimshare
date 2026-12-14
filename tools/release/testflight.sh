#!/bin/sh
# NimShare iOS: archivieren und zu App Store Connect (TestFlight) hochladen.
# Der Build ist danach auch für die Einreichung im App Store nutzbar.
# Zugang: App-Store-Connect-API-Schlüssel des Teams KQGPPH4S33 (liegt nur lokal,
# nie im Repo): ~/.appstoreconnect/private_keys/AuthKey_<KEY_ID>.p8
#   ASC_KEY_ID=…  ASC_ISSUER_ID=…  tools/release/testflight.sh
set -eu
cd "$(dirname "$0")/../../ios"
: "${ASC_KEY_ID:?ASC_KEY_ID fehlt}"; : "${ASC_ISSUER_ID:?ASC_ISSUER_ID fehlt}"
KEY_PATH="$HOME/.appstoreconnect/private_keys/AuthKey_${ASC_KEY_ID}.p8"
[ -f "$KEY_PATH" ] || { echo "Schlüssel fehlt: $KEY_PATH"; exit 1; }
BUILD=$(grep 'CURRENT_PROJECT_VERSION' project.yml | head -1 | tr -dc '0-9')
OUT="${TMPDIR:-/tmp}/nimshare-testflight-$BUILD"
AUTH="-allowProvisioningUpdates -authenticationKeyPath $KEY_PATH -authenticationKeyID $ASC_KEY_ID -authenticationKeyIssuerID $ASC_ISSUER_ID"
find . -name '* 2.*' -print | grep -q . && { echo "iCloud-Kopien (* 2.*) zuerst entfernen"; exit 1; }
echo "NimShare (Build $BUILD): Projekt erzeugen …"
xcodegen generate -q
rm -rf "$OUT"
echo "Archivieren …"
xcodebuild -project NimShare.xcodeproj -scheme NimShare -configuration Release -destination 'generic/platform=iOS' \
  -archivePath "$OUT/NimShare.xcarchive" $AUTH archive -quiet
echo "Hochladen …"
xcodebuild -exportArchive -archivePath "$OUT/NimShare.xcarchive" -exportOptionsPlist ../tools/release/ExportOptions-AppStore.plist \
  -exportPath "$OUT/export" $AUTH
echo "Fertig: Build $BUILD ist hochgeladen. In App Store Connect › TestFlight erscheint er nach der Verarbeitung."
