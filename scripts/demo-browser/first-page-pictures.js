// Takes the two pictures on the site's first page (Modules.Records.UI/Pages/Account/Login.cshtml): the seeded burglary report,
// open as a records clerk at a desk and as a patrol officer on a phone. Run it again when the report's page or the menu changes,
// then look at the first page and commit the files.
//
//   Authentication__RequireMfa=false scripts/run-local-demo.sh --fresh
//   node scripts/demo-browser/first-page-pictures.js
//
// It makes the two accounts itself, on a local instance only (pictures.js).
const path = require('path');
const { clerkAndOfficer, picture } = require('./pictures');

const route = process.env.PICTURE_REPORT || '/app/incidents/by-number/10000';
const file = (name) => path.join(__dirname, '../../Modules.Records.UI/wwwroot/images/first-page', name);

(async () => {
  const { clerk, officer } = await clerkAndOfficer();
  // Sizes: Login.cshtml's width and height attributes are these, times the scale.
  await picture({ account: clerk, route, file: file('report-desk.webp'), width: 1280, height: 800, scale: 1.125 });
  await picture({ account: officer, route, file: file('report-phone.webp'), width: 390, height: 780, scale: 2, hasTouch: true });
})().catch((e) => {
  console.error(e.message);
  process.exit(1);
});
