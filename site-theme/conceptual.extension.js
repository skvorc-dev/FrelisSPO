/**
 * Keep root toc.yml exclusively in the left sidebar (3-column R2-2A layout)
 * instead of duplicating all grouped sections into the top navbar.
 */
exports.preTransform = function (model) {
  model._navRel = "";
  model._navPath = "";
  return model;
};

exports.postTransform = function (model) {
  model._navRel = "";
  model._navPath = "";
  if (model._tocPath) {
    model._disableToc = false;
  }
  return model;
};
