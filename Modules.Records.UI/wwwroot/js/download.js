// Saves text the page already holds as a file (roadmap 1.26: the configuration export). The page builds the file in its
// own circuit, for the agency the user is working in, rather than linking to an /api route, which acts as the user's
// primary agency.
window.authorityDownload = function (fileName, contentType, text) {
    var url = URL.createObjectURL(new Blob([text], { type: contentType }));
    var link = document.createElement('a');
    link.href = url;
    link.download = fileName;
    document.body.appendChild(link);
    link.click();
    link.remove();
    setTimeout(function () { URL.revokeObjectURL(url); }, 0);
};
