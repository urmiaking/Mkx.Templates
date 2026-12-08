(() => {
    window.Mkx = window.Mkx || {};
    if (window.Mkx.developerSignaturePrinted) return;
    window.Mkx.developerSignaturePrinted = true;

    const signature = [
        "+-----------------------------------------------------------------------------------------------+",
        "|                                                                                               |",
        "|  #   #  ###   ####  ###  #   # ####    #   # #   #  ###  ####   ###  ####   ###  ####  #####  |",
        "|  ## ## #   # #     #   # #   # #   #   #  #  #   # #   # #   # #   # #   # #   # #   #   #    |",
        "|  # # # #####  ###  #   # #   # #   #   ###   ##### #   # #   # ##### #   # ##### #   #   #    |",
        "|  #   # #   #     # #   # #   # #   #   #  #  #   # #   # #   # #   # #   # #   # #   #   #    |",
        "|  #   # #   # ####   ###   ###  ####    #   # #   #  ###  ####  #   # ####  #   # ####  #####  |",
        "|                                                                                               |",
        "+-----------------------------------------------------------------------------------------------+",
    ].join('\n');

    console.log('%c' + signature, 'color: #10b981; font-family: monospace; font-weight: bold;');
    console.log('%cCrafted with care by Masoud Khodadadi.',
        'color: #10b981; font-family: monospace; font-weight: bold;');
})();
