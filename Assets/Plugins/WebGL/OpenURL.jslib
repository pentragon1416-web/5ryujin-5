mergeInto(LibraryManager.library, {
  OpenNewTab: function (url) {
    const str = UTF8ToString(url);
    console.log("OpenNewTab:", str);
    window.open(str, "_blank");
  },
  NavigateCurrentPage: function (url) {
    const str = UTF8ToString(url);

    try {
      window.top.location.href = str;
    } catch (error) {
      window.location.href = str;
    }
  },
});
